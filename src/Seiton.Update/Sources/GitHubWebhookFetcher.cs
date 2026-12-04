using System.Text;
using System.Text.Json;
using Seiton.Update.Model;
using Seiton.Update.Parsers;
using Seiton.Update.Services;

namespace Seiton.Update.Sources;

internal sealed class GitHubWebhookFetcher
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    // SchemaStore schema, GitHub Docs events reference, actions/languageservices schema.
    private const int SourceUrlCount = 3;

    public async Task<SourceManifestEntry> FetchAsync(string repoRoot, bool excludeSchemaOnly = false)
    {
        await FetchSourceFilesAsync(repoRoot);
        ParseLocalSourceFiles(repoRoot);
        MergeParsedSources(repoRoot, excludeSchemaOnly);

        var paths = Paths(repoRoot);
        var schemaHash = SourceContentHasher.ComputeSha256(File.ReadAllText(paths.RawSchemaPath));
        var docsHash = SourceContentHasher.ComputeSha256(File.ReadAllText(paths.RawDocsPath));
        var languageServicesHash = SourceContentHasher.ComputeSha256(File.ReadAllText(paths.RawLanguageServicesPath));
        var sourceUrls = ManifestSourceUrls.Resolve(repoRoot, "webhooks", SourceUrlCount).ToList();

        return new SourceManifestEntry
        {
            Dataset = "webhooks",
            SourceUrls = sourceUrls,
            FetchedAtUtc = DateTimeOffset.UtcNow.ToString("O"),
            RawFileHashes = new Dictionary<string, string>
            {
                [Path.GetFileName(paths.RawSchemaPath)] = schemaHash,
                [Path.GetFileName(paths.RawDocsPath)] = docsHash,
                [Path.GetFileName(paths.RawLanguageServicesPath)] = languageServicesHash,
            },
        };
    }

    public async Task FetchSourceFilesAsync(string repoRoot)
    {
        UpdateLogger.Info("[fetch:webhooks:sources] downloading official GitHub source files...");

        using var client = new HttpClient();
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Seiton.Update/1.0");
        client.Timeout = TimeSpan.FromSeconds(60);

        var urls = ManifestSourceUrls.Resolve(repoRoot, "webhooks", SourceUrlCount);
        var schemaContent = await client.GetStringAsync(urls[0]);
        var docsContent = await client.GetStringAsync(urls[1]);
        var languageServicesContent = await client.GetStringAsync(urls[2]);
        var schemaHash = SourceContentHasher.ComputeSha256(schemaContent);
        var docsHash = SourceContentHasher.ComputeSha256(docsContent);
        var languageServicesHash = SourceContentHasher.ComputeSha256(languageServicesContent);
        UpdateLogger.Info($"[fetch:webhooks:sources] downloaded schema={schemaContent.Length} bytes ({schemaHash[..16]}...), docs={docsContent.Length} bytes ({docsHash[..16]}...), languageservices={languageServicesContent.Length} bytes ({languageServicesHash[..16]}...)");

        var paths = Paths(repoRoot);
        Directory.CreateDirectory(Path.GetDirectoryName(paths.RawSchemaPath)!);
        Directory.CreateDirectory(Path.GetDirectoryName(paths.RawDocsPath)!);

        File.WriteAllText(paths.RawSchemaPath, TextNormalization.NormalizeToLf(schemaContent));
        File.WriteAllText(paths.RawDocsPath, TextNormalization.NormalizeToLf(docsContent));
        File.WriteAllText(paths.RawLanguageServicesPath, TextNormalization.NormalizeToLf(languageServicesContent));

        UpdateLogger.Info($"[fetch:webhooks:sources] wrote {paths.RawSchemaPath}");
        UpdateLogger.Info($"[fetch:webhooks:sources] wrote {paths.RawDocsPath}");
        UpdateLogger.Info($"[fetch:webhooks:sources] wrote {paths.RawLanguageServicesPath}");
    }

    public void ParseLocalSourceFiles(string repoRoot)
    {
        var paths = Paths(repoRoot);
        if (!File.Exists(paths.RawSchemaPath) || !File.Exists(paths.RawDocsPath) || !File.Exists(paths.RawLanguageServicesPath))
        {
            throw new FileNotFoundException(
                "Webhook raw source files are missing. Run fetch-webhooks-sources first.",
                paths.RawSchemaPath);
        }

        UpdateLogger.Info("[parse:webhooks:sources] parsing local raw source files...");

        var raw = ReadRawSources(repoRoot);
        var schemaEvents = ParseSchemaJson(raw.SchemaContent);

        var docsParser = new GitHubDocsWebhookMarkdownParser();
        var docsEventNames = docsParser.ParseEventNames(raw.DocsContent);
        var docsActivityTypes = docsParser.ParseActivityTypesByEvent(raw.DocsContent);

        var parsedSchema = new ParsedSchemaSnapshot
        {
            SchemaVersion = 1,
            Source = "github-workflow-schema-raw",
            RawSources = Stage2ArtifactRawSources.FromFiles((paths.RawSchemaPath, Path.GetFileName(paths.RawSchemaPath))),
            Events = schemaEvents
                .OrderBy(static x => x.Name, StringComparer.Ordinal)
                .Select(static x => new ParsedWebhookEvent
                {
                    Name = x.Name,
                    ActivityTypes = x.ActivityTypes is null ? null : x.ActivityTypes.ToList(),
                })
                .ToList(),
        };

        var parsedDocs = new ParsedDocsSnapshot
        {
            SchemaVersion = 1,
            Source = "github-docs-markdown-raw",
            RawSources = Stage2ArtifactRawSources.FromFiles((paths.RawDocsPath, Path.GetFileName(paths.RawDocsPath))),
            Events = docsEventNames
                .OrderBy(static x => x, StringComparer.Ordinal)
                .Select(name => new ParsedDocsWebhookEvent
                {
                    Name = name,
                    HasParseableActivityTypes = docsActivityTypes.TryGetValue(name, out _),
                    ActivityTypes = docsActivityTypes.TryGetValue(name, out var values)
                        ? values?.ToList()
                        : null,
                })
                .ToList(),
        };

        // Drift report source only. Stage 3 compares it with the snapshot and never merges it.
        var parsedLanguageServices = new ParsedSchemaSnapshot
        {
            SchemaVersion = 1,
            Source = "actions-languageservices-workflow-schema-raw",
            RawSources = Stage2ArtifactRawSources.FromFiles((paths.RawLanguageServicesPath, Path.GetFileName(paths.RawLanguageServicesPath))),
            Events = LanguageServicesWorkflowSchemaParser.ParseEvents(File.ReadAllText(paths.RawLanguageServicesPath))
                .Select(static x => new ParsedWebhookEvent
                {
                    Name = x.Name,
                    ActivityTypes = x.ActivityTypes is null ? null : x.ActivityTypes.ToList(),
                })
                .ToList(),
        };

        Directory.CreateDirectory(Path.GetDirectoryName(paths.ParsedSchemaPath)!);
        Directory.CreateDirectory(Path.GetDirectoryName(paths.ParsedDocsPath)!);
        File.WriteAllText(paths.ParsedSchemaPath, TextNormalization.NormalizeToLf(JsonSerializer.Serialize(parsedSchema, JsonOptions)));
        File.WriteAllText(paths.ParsedDocsPath, TextNormalization.NormalizeToLf(JsonSerializer.Serialize(parsedDocs, JsonOptions)));
        File.WriteAllText(paths.ParsedLanguageServicesPath, TextNormalization.NormalizeToLf(JsonSerializer.Serialize(parsedLanguageServices, JsonOptions)));

        UpdateLogger.Info($"[parse:webhooks:sources] wrote {paths.ParsedSchemaPath}");
        UpdateLogger.Info($"[parse:webhooks:sources] wrote {paths.ParsedDocsPath}");
        UpdateLogger.Info($"[parse:webhooks:sources] wrote {paths.ParsedLanguageServicesPath}");
    }

    public void MergeParsedSources(string repoRoot, bool excludeSchemaOnly = false)
    {
        var paths = Paths(repoRoot);
        if (!File.Exists(paths.ParsedSchemaPath) || !File.Exists(paths.ParsedDocsPath) || !File.Exists(paths.ParsedLanguageServicesPath))
        {
            throw new FileNotFoundException(
                "Webhook parsed source files are missing. Run parse-webhooks-sources first.",
                paths.ParsedSchemaPath);
        }

        UpdateLogger.Info($"[merge:webhooks:sources] merging parsed sources (excludeSchemaOnly={excludeSchemaOnly})...");

        var parsedSchemaText = File.ReadAllText(paths.ParsedSchemaPath);
        var parsedDocsText = File.ReadAllText(paths.ParsedDocsPath);

        var parsedSchema = JsonSerializer.Deserialize<ParsedSchemaSnapshot>(parsedSchemaText, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
        }) ?? throw new InvalidDataException($"Invalid parsed schema snapshot: {paths.ParsedSchemaPath}");

        var parsedDocs = JsonSerializer.Deserialize<ParsedDocsSnapshot>(parsedDocsText, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
        }) ?? throw new InvalidDataException($"Invalid parsed docs snapshot: {paths.ParsedDocsPath}");

        var schemaEvents = parsedSchema.Events
            .Select(static x => WebhookEventModel.Create(x.Name, x.ActivityTypes is null ? null : x.ActivityTypes.ToArray()))
            .OrderBy(static x => x.Name, StringComparer.Ordinal)
            .ToArray();

        var docsEventNames = parsedDocs.Events
            .Select(static x => x.Name)
            .Where(static x => !string.IsNullOrWhiteSpace(x))
            .ToHashSet(StringComparer.Ordinal);

        var docsActivityTypes = parsedDocs.Events
            .Where(static x => x.HasParseableActivityTypes)
            .ToDictionary(
                static x => x.Name,
                static x => (IReadOnlyList<string>?)x.ActivityTypes,
                StringComparer.Ordinal);

        var events = MergeOfficialSources(schemaEvents, docsEventNames, docsActivityTypes, excludeSchemaOnly);
        events = ApplySupplementalActivityTypes(events, paths.SupplementalActivityTypesPath);
        UpdateLogger.Info($"[merge:webhooks:sources] normalized {events.Count} events.");

        WriteOfficialSourceDiffReport(repoRoot, schemaEvents, docsEventNames, docsActivityTypes, excludeSchemaOnly);

        var parsedLanguageServices = JsonSerializer.Deserialize<ParsedSchemaSnapshot>(File.ReadAllText(paths.ParsedLanguageServicesPath), new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
        }) ?? throw new InvalidDataException($"Invalid parsed languageservices snapshot: {paths.ParsedLanguageServicesPath}");
        var languageServicesEvents = parsedLanguageServices.Events
            .Select(static x => WebhookEventModel.Create(x.Name, x.ActivityTypes is null ? null : x.ActivityTypes.ToArray()))
            .ToArray();
        WriteLanguageServicesDriftReport(paths.LanguageServicesDriftReportPath, events, languageServicesEvents);

        var snapshotJson = SerializeSnapshot(events);
        var existing = File.Exists(paths.MergedSnapshotPath)
            ? TextNormalization.NormalizeToLf(File.ReadAllText(paths.MergedSnapshotPath))
            : string.Empty;

        if (!string.Equals(existing, snapshotJson, StringComparison.Ordinal))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(paths.MergedSnapshotPath)!);
            File.WriteAllText(paths.MergedSnapshotPath, snapshotJson);
            UpdateLogger.Info($"[merge:webhooks:sources] updated {paths.MergedSnapshotPath}");
        }
        else
        {
            UpdateLogger.Info("[merge:webhooks:sources] snapshot already up to date.");
        }
    }

    private static (string SchemaContent, string DocsContent) ReadRawSources(string repoRoot)
    {
        var paths = Paths(repoRoot);
        return (
            File.ReadAllText(paths.RawSchemaPath),
            File.ReadAllText(paths.RawDocsPath));
    }

    private static WebhookPaths Paths(string repoRoot)
    {
        var baseDir = Path.Combine(repoRoot, "data", "sources", "webhooks", "github");
        return new WebhookPaths
        {
            RawSchemaPath = Path.Combine(baseDir, "raw", "github-workflow.schema.json"),
            RawDocsPath = Path.Combine(baseDir, "raw", "events-that-trigger-workflows.docs.md"),
            RawLanguageServicesPath = Path.Combine(baseDir, "raw", "languageservices-workflow-v1.0.json"),
            ParsedSchemaPath = Path.Combine(baseDir, "parsed", "schema-webhook-events.json"),
            ParsedDocsPath = Path.Combine(baseDir, "parsed", "docs-webhook-events.json"),
            ParsedLanguageServicesPath = Path.Combine(baseDir, "parsed", "languageservices-webhook-events.json"),
            SupplementalActivityTypesPath = Path.Combine(baseDir, "supplemental-activity-types.json"),
            MergedSnapshotPath = Path.Combine(baseDir, "webhook_types.json"),
            LanguageServicesDriftReportPath = Path.Combine(repoRoot, "data", "sources", "reports", "languageservices-webhooks-drift.md"),
        };
    }

    private static IReadOnlyList<WebhookEventModel> MergeOfficialSources(
        IReadOnlyList<WebhookEventModel> schemaEvents,
        ISet<string> docsEventNames,
        IReadOnlyDictionary<string, IReadOnlyList<string>?> docsActivityTypes,
        bool excludeSchemaOnly)
    {
        // Start from Docs because Docs are the normative value source for activity types.
        var merged = new Dictionary<string, WebhookEventModel>(StringComparer.Ordinal);
        foreach (var pair in docsActivityTypes)
        {
            merged[pair.Key] = WebhookEventModel.Create(pair.Key, pair.Value);
        }

        // Apply schema fallback for docs-known events when docs activity-types are unavailable/unparseable.
        foreach (var model in schemaEvents)
        {
            if (merged.ContainsKey(model.Name))
            {
                continue;
            }

            if (docsEventNames.Contains(model.Name))
            {
                merged[model.Name] = WebhookEventModel.Create(model.Name, model.ActivityTypes);
            }
        }

        // Include schema-only events by default for compatibility with preview/source lag.
        if (!excludeSchemaOnly)
        {
            foreach (var model in schemaEvents)
            {
                if (!merged.ContainsKey(model.Name))
                {
                    merged[model.Name] = WebhookEventModel.Create(model.Name, model.ActivityTypes);
                }
            }
        }

        // Docs-only events that may not have a parseable table row still need to exist.
        foreach (var supplemental in LocalSupplementalEvents)
        {
            if (!merged.ContainsKey(supplemental.Name))
            {
                merged[supplemental.Name] = WebhookEventModel.Create(supplemental.Name, supplemental.ActivityTypes);
            }
        }

        return merged.Values
            .OrderBy(static x => x.Name, StringComparer.Ordinal)
            .ToArray();
    }

    // Activity types that GitHub accepts but the official sources do not list yet (for example "stacked").
    // The file is hand-written. An entry can only extend an event that the official sources already know.
    private static IReadOnlyList<WebhookEventModel> ApplySupplementalActivityTypes(
        IReadOnlyList<WebhookEventModel> events,
        string supplementalPath)
    {
        if (!File.Exists(supplementalPath))
        {
            return events;
        }

        var supplemental = JsonSerializer.Deserialize<SupplementalActivityTypesSnapshot>(File.ReadAllText(supplementalPath), new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
        }) ?? throw new InvalidDataException($"Invalid supplemental activity types file: {supplementalPath}");

        var merged = events.ToDictionary(static x => x.Name, StringComparer.Ordinal);
        var added = 0;
        foreach (var entry in supplemental.Events)
        {
            if (!merged.TryGetValue(entry.Name, out var existing))
            {
                throw new InvalidDataException(
                    $"{Path.GetFileName(supplementalPath)}: event '{entry.Name}' is not in the official sources. Check the event name.");
            }

            if (existing.ActivityTypes is null)
            {
                throw new InvalidDataException(
                    $"{Path.GetFileName(supplementalPath)}: event '{entry.Name}' accepts any activity type, so it cannot be extended. Remove the entry.");
            }

            var redundant = entry.ActivityTypes.Where(x => existing.ActivityTypes.Contains(x, StringComparer.Ordinal)).ToArray();
            if (redundant.Length > 0)
            {
                UpdateLogger.Warn($"[merge:webhooks:sources] {Path.GetFileName(supplementalPath)}: '{entry.Name}' already has [{string.Join(", ", redundant)}] in the official sources. Remove them from the file.");
            }

            var types = existing.ActivityTypes
                .Concat(entry.ActivityTypes)
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            added += types.Length - existing.ActivityTypes.Count;
            merged[entry.Name] = WebhookEventModel.Create(entry.Name, types);
        }

        UpdateLogger.Info($"[merge:webhooks:sources] merged {added} supplemental activity types from {Path.GetFileName(supplementalPath)}");

        return merged.Values
            .OrderBy(static x => x.Name, StringComparer.Ordinal)
            .ToArray();
    }

    // Parse the SchemaStore github-workflow.json schema.
    // Navigation: properties.on.oneOf -> find the object form -> properties -> event entries.
    // Activity types come from properties.types.items.enum within each event object.
    // Events with no types property => empty list.
    // Events with types property but no items.enum => null (unconstrained, e.g. repository_dispatch).
    private static IReadOnlyList<WebhookEventModel> ParseSchemaJson(string schemaJson)
    {
        using var doc = JsonDocument.Parse(schemaJson);
        var root = doc.RootElement;

        var objectForm = FindOnObjectForm(root);
        if (objectForm is null)
        {
            throw new InvalidDataException("Cannot locate the on: object form in the GitHub workflow schema.");
        }

        if (!objectForm.Value.TryGetProperty("properties", out var eventProperties))
        {
            throw new InvalidDataException("Cannot find properties under the on: object form.");
        }

        var events = new List<WebhookEventModel>();
        foreach (var prop in eventProperties.EnumerateObject())
        {
            var name = prop.Name;
            // Skip non-event structural keys
            if (name is "additionalProperties" or "$comment")
            {
                continue;
            }

            var activityTypes = ExtractActivityTypes(root, prop.Value);
            var model = ApplyOverride(WebhookEventModel.Create(name, activityTypes));
            events.Add(model);
        }

        // Merge Seiton-specific supplemental events (only those not already present)
        var eventNames = new HashSet<string>(events.Select(static e => e.Name), StringComparer.Ordinal);
        foreach (var supplemental in LocalSupplementalEvents)
        {
            if (!eventNames.Contains(supplemental.Name))
            {
                events.Add(supplemental);
            }
        }

        return events.OrderBy(static x => x.Name, StringComparer.Ordinal).ToArray();
    }

    // SchemaStore JSON schema limitations vs. GitHub documentation:
    //
    //   repository_dispatch: The schema uses a generic eventObject ($ref only, no properties override).
    //     The eventObject definition is just {oneOf: [{type:object},{type:null}]} with no types property.
    //     This makes it indistinguishable from events that truly have no types (empty array).
    //     However, repository_dispatch users can define arbitrary types at workflow call time
    //     (https://docs.github.com/en/actions/using-workflows/events-that-trigger-workflows#repository_dispatch).
    //     We override to null (unconstrained) to match the actionlint reference and preserve correct lint behavior.
    //
    //   watch: The schema inherits eventObject with no types override, but GitHub docs define one activity
    //     type: "started". SchemaStore is missing this override. We restore it here to match documentation.
    private static readonly Dictionary<string, IReadOnlyList<string>?> SchemaStoreGapOverrides =
        new(StringComparer.Ordinal)
        {
            ["repository_dispatch"] = null,   // user-defined types; JSON schema cannot express this
            ["watch"] = ["started"],           // SchemaStore missing this override; see GitHub docs
        };

    private static WebhookEventModel ApplyOverride(WebhookEventModel model)
    {
        if (SchemaStoreGapOverrides.TryGetValue(model.Name, out var overriddenTypes))
        {
            return model with { ActivityTypes = WebhookEventModel.NormalizeActivityTypes(overriddenTypes) };
        }

        return model;
    }

    // Official GitHub documentation may include events that are not present in the current
    // SchemaStore workflow schema. These are appended during normalization to keep the
    // snapshot aligned with Seiton's spec contract.
    private static readonly WebhookEventModel[] LocalSupplementalEvents =
    [
        new("image_version", []),   // present in GitHub Docs, currently absent from SchemaStore
    ];

    // Find the oneOf branch that is type: "object" and has webhook event properties.
    private static JsonElement? FindOnObjectForm(JsonElement root)
    {
        if (!TryNavigate(root, out var onSchema, "properties", "on"))
        {
            return null;
        }

        // Search in oneOf for the object form
        if (onSchema.TryGetProperty("oneOf", out var oneOf))
        {
            foreach (var sub in oneOf.EnumerateArray())
            {
                if (sub.TryGetProperty("type", out var type)
                    && type.GetString() == "object"
                    && sub.TryGetProperty("properties", out _))
                {
                    return sub;
                }
            }
        }

        return null;
    }

    // Extract activity types from an event's JSON schema object.
    // Returns null for unconstrained types, empty list for no-types, or a list of specific types.
    private static IReadOnlyList<string>? ExtractActivityTypes(JsonElement root, JsonElement eventSchema)
    {
        // Step 1: find the innermost "properties" element without resolving $ref at the event level.
        //   - Some events co-locate $ref + inline properties (e.g. check_run, issues).
        //     Inline properties override the $ref target; walk inline first.
        //   - pull_request/pull_request_target use oneOf → allOf nesting.
        var properties = FindProperties(root, eventSchema);

        if (properties is null)
        {
            // No inline/combiner properties found; try resolving the top-level $ref.
            if (eventSchema.TryGetProperty("$ref", out var topRef))
            {
                var refPath = topRef.GetString();
                if (refPath?.StartsWith("#/") == true)
                {
                    var target = NavigatePath(root, refPath[2..].Split('/'));
                    if (target.HasValue)
                    {
                        properties = FindProperties(root, target.Value);
                    }
                }
            }
        }

        if (properties is null)
        {
            // No properties section found; event fires without types (e.g. push, fork).
            return [];
        }

        if (!properties.Value.TryGetProperty("types", out var typesProp))
        {
            // Properties section exists but no "types" key; event has no activity types.
            return [];
        }

        // For the types property, prefer inline "items" over resolving its own $ref.
        // e.g. issues: types has { "$ref": "#/definitions/types", "items": { "enum": [...] }, "default" }
        // The inline items.enum overrides the base $ref.
        if (!typesProp.TryGetProperty("items", out var itemsEl))
        {
            // No inline items; try resolving types $ref
            if (typesProp.TryGetProperty("$ref", out var typesRef))
            {
                var refPath = typesRef.GetString();
                if (refPath?.StartsWith("#/") == true)
                {
                    var target = NavigatePath(root, refPath[2..].Split('/'));
                    if (target.HasValue && target.Value.TryGetProperty("items", out itemsEl))
                    {
                        // use items from resolved definition
                    }
                    else
                    {
                        return null; // types exists but no items -> unconstrained
                    }
                }
                else
                {
                    return null;
                }
            }
            else
            {
                return null; // types present, no items, no $ref -> unconstrained
            }
        }

        if (itemsEl.TryGetProperty("enum", out var enumValues))
        {
            var list = new List<string>();
            foreach (var value in enumValues.EnumerateArray())
            {
                var s = value.GetString();
                if (s is not null)
                {
                    list.Add(s);
                }
            }

            return WebhookEventModel.NormalizeActivityTypes(list)!;
        }

        // items exists but no enum -> unconstrained types (user-defined, like repository_dispatch)
        return null;
    }

    // Find the innermost properties object, traversing allOf/oneOf/anyOf WITHOUT resolving
    // top-level $ref (inline properties always win over a $ref sibling).
    private static JsonElement? FindProperties(JsonElement root, JsonElement schema)
    {
        // Prefer inline properties at this level (even when $ref is also present as a sibling)
        if (schema.TryGetProperty("properties", out var props))
        {
            return props;
        }

        // Traverse combiners; for pure $ref sub-schemas resolve them before recursing
        foreach (var combiner in new[] { "allOf", "oneOf", "anyOf" })
        {
            if (schema.TryGetProperty(combiner, out var arr))
            {
                foreach (var sub in arr.EnumerateArray())
                {
                    // Only resolve $ref when the sub-schema has no inline keywords of interest
                    var toSearch = sub.TryGetProperty("$ref", out _) && !sub.TryGetProperty("properties", out _)
                        ? ResolveRef(root, sub)
                        : sub;
                    var found = FindProperties(root, toSearch);
                    if (found.HasValue)
                    {
                        return found;
                    }
                }
            }
        }

        return null;
    }

    private static JsonElement ResolveRef(JsonElement root, JsonElement schema)
    {
        if (schema.TryGetProperty("$ref", out var refProp))
        {
            var refPath = refProp.GetString();
            if (refPath?.StartsWith("#/") == true)
            {
                var target = NavigatePath(root, refPath[2..].Split('/'));
                if (target.HasValue)
                {
                    return target.Value;
                }
            }
        }

        return schema;
    }

    private static JsonElement? NavigatePath(JsonElement root, string[] parts)
    {
        var current = root;
        foreach (var part in parts)
        {
            if (!current.TryGetProperty(part, out current))
            {
                return null;
            }
        }

        return current;
    }

    private static bool TryNavigate(JsonElement root, out JsonElement result, params string[] path)
    {
        var current = root;
        foreach (var key in path)
        {
            if (!current.TryGetProperty(key, out current))
            {
                result = default;
                return false;
            }
        }

        result = current;
        return true;
    }

    private static string SerializeSnapshot(IReadOnlyList<WebhookEventModel> events)
    {
        var snapshot = new List<object>();
        foreach (var e in events)
        {
            if (e.ActivityTypes is null)
            {
                snapshot.Add(new { name = e.Name, activityTypes = (object?)null });
            }
            else
            {
                snapshot.Add(new { name = e.Name, activityTypes = e.ActivityTypes });
            }
        }

        var doc = new { schemaVersion = 1, source = "github-official-merged-snapshot", events = snapshot };
        var json = JsonSerializer.Serialize(doc, new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        });
        return TextNormalization.NormalizeToLf(json);
    }

    private static void WriteOfficialSourceDiffReport(
        string repoRoot,
        IReadOnlyList<WebhookEventModel> schemaEvents,
        ISet<string> docsEventNames,
        IReadOnlyDictionary<string, IReadOnlyList<string>?> docsActivityTypes,
        bool excludeSchemaOnly)
    {
        var schemaMap = schemaEvents.ToDictionary(static x => x.Name, StringComparer.Ordinal);
        var docsNames = docsEventNames.OrderBy(static x => x, StringComparer.Ordinal).ToArray();
        var schemaNames = schemaMap.Keys.OrderBy(static x => x, StringComparer.Ordinal).ToArray();

        var docsOnly = docsNames.Where(x => !schemaMap.ContainsKey(x)).ToArray();
        var schemaOnly = schemaNames.Where(x => !docsEventNames.Contains(x)).ToArray();

        var mismatches = new List<(string EventName, IReadOnlyList<string>? Schema, IReadOnlyList<string>? Docs)>();
        foreach (var name in docsNames)
        {
            if (!schemaMap.TryGetValue(name, out var schemaEvent))
            {
                continue;
            }

            if (!docsActivityTypes.TryGetValue(name, out var docsTypes))
            {
                // Docs heading exists but activity-types table is unavailable/unparseable.
                continue;
            }

            if (!AreSameTypes(schemaEvent.ActivityTypes, docsTypes))
            {
                mismatches.Add((name, schemaEvent.ActivityTypes, docsTypes));
            }
        }

        var reportDir = Path.Combine(repoRoot, "data", "sources", "reports");
        Directory.CreateDirectory(reportDir);
        var reportPath = Path.Combine(reportDir, "official-webhooks-source-diff.md");

        var sb = new StringBuilder();
        sb.AppendLine("# Official Source Diff Report: webhooks");
        sb.AppendLine();
        sb.AppendLine("- source-a: parsed schema input (raw schema file in-repo)");
        sb.AppendLine("- source-b: parsed docs input (raw GitHub Docs markdown in-repo)");
        sb.AppendLine($"- exclude-schema-only: {excludeSchemaOnly}");
        sb.AppendLine($"- generated-at-utc: {DateTime.UtcNow:O}");
        sb.AppendLine();
        sb.AppendLine("Policy: normalized snapshot follows GitHub Docs for activity types when Docs table is parseable.");
        sb.AppendLine();

        sb.AppendLine("## Activity Type Mismatches");
        if (mismatches.Count == 0)
        {
            sb.AppendLine("- none");
        }
        else
        {
            foreach (var mismatch in mismatches.OrderBy(static x => x.EventName, StringComparer.Ordinal))
            {
                sb.AppendLine($"- {mismatch.EventName}");
                sb.AppendLine($"  - schema: {FormatTypes(mismatch.Schema)}");
                sb.AppendLine($"  - docs: {FormatTypes(mismatch.Docs)}");
            }
        }

        sb.AppendLine();
        sb.AppendLine("## Docs Only Events");
        if (docsOnly.Length == 0)
        {
            sb.AppendLine("- none");
        }
        else
        {
            foreach (var name in docsOnly)
            {
                sb.AppendLine($"- {name}");
            }
        }

        sb.AppendLine();
        sb.AppendLine("## Schema Only Events");
        if (schemaOnly.Length == 0)
        {
            sb.AppendLine("- none");
        }
        else
        {
            foreach (var name in schemaOnly)
            {
                sb.AppendLine($"- {name}");
            }
        }

        File.WriteAllText(reportPath, TextNormalization.NormalizeToLf(sb.ToString()));
    }

    // Compares the canonical snapshot with the actions/languageservices schema. The report accepts nothing:
    // a difference is a prompt for a person to check and, when confirmed, to edit the supplemental file.
    // No timestamp: the weekly workflow opens a pull request when this file changes.
    private static void WriteLanguageServicesDriftReport(
        string reportPath,
        IReadOnlyList<WebhookEventModel> snapshotEvents,
        IReadOnlyList<WebhookEventModel> languageServicesEvents)
    {
        var snapshotMap = snapshotEvents.ToDictionary(static x => x.Name, StringComparer.Ordinal);
        var languageServicesMap = languageServicesEvents.ToDictionary(static x => x.Name, StringComparer.Ordinal);

        var sb = new StringBuilder();
        sb.AppendLine("# Drift Report: webhooks snapshot and actions/languageservices");
        sb.AppendLine();
        sb.AppendLine("- snapshot: webhook_types.json (official sources and supplemental-activity-types.json)");
        sb.AppendLine("- languageservices: workflow-v1.0.json of actions/languageservices (raw file in-repo)");
        sb.AppendLine();
        sb.AppendLine("Policy: this report changes nothing in the snapshot. When a difference is a value that GitHub accepts, add it to supplemental-activity-types.json.");
        sb.AppendLine();

        sb.AppendLine("## Activity Type Differences");
        var differences = 0;
        foreach (var snapshotEvent in snapshotEvents.OrderBy(static x => x.Name, StringComparer.Ordinal))
        {
            if (!languageServicesMap.TryGetValue(snapshotEvent.Name, out var languageServicesEvent))
            {
                continue;
            }

            var snapshotTypes = snapshotEvent.ActivityTypes;
            var languageServicesTypes = languageServicesEvent.ActivityTypes;
            if (snapshotTypes is null && languageServicesTypes is null)
            {
                continue;
            }

            if (snapshotTypes is null || languageServicesTypes is null)
            {
                differences++;
                sb.AppendLine($"- {snapshotEvent.Name}");
                sb.AppendLine($"  - snapshot: {FormatTypes(snapshotTypes)}");
                sb.AppendLine($"  - languageservices: {FormatTypes(languageServicesTypes)}");
                continue;
            }

            var onlyLanguageServices = languageServicesTypes.Except(snapshotTypes, StringComparer.Ordinal).ToArray();
            var onlySnapshot = snapshotTypes.Except(languageServicesTypes, StringComparer.Ordinal).ToArray();
            if (onlyLanguageServices.Length == 0 && onlySnapshot.Length == 0)
            {
                continue;
            }

            differences++;
            sb.AppendLine($"- {snapshotEvent.Name}");
            if (onlyLanguageServices.Length > 0)
            {
                sb.AppendLine($"  - only in languageservices: {FormatTypes(onlyLanguageServices)}");
            }

            if (onlySnapshot.Length > 0)
            {
                sb.AppendLine($"  - only in snapshot: {FormatTypes(onlySnapshot)}");
            }
        }

        if (differences == 0)
        {
            sb.AppendLine("- none");
        }

        AppendEventNameSection(sb, "Events Only in languageservices", languageServicesMap.Keys.Where(x => !snapshotMap.ContainsKey(x)));
        AppendEventNameSection(sb, "Events Only in Snapshot", snapshotMap.Keys.Where(x => !languageServicesMap.ContainsKey(x)));

        Directory.CreateDirectory(Path.GetDirectoryName(reportPath)!);
        File.WriteAllText(reportPath, TextNormalization.NormalizeToLf(sb.ToString()));
    }

    private static void AppendEventNameSection(StringBuilder sb, string title, IEnumerable<string> names)
    {
        sb.AppendLine();
        sb.AppendLine($"## {title}");
        var ordered = names.OrderBy(static x => x, StringComparer.Ordinal).ToArray();
        if (ordered.Length == 0)
        {
            sb.AppendLine("- none");
            return;
        }

        foreach (var name in ordered)
        {
            sb.AppendLine($"- {name}");
        }
    }

    private static bool AreSameTypes(IReadOnlyList<string>? left, IReadOnlyList<string>? right)
    {
        if (left is null && right is null)
        {
            return true;
        }

        if (left is null || right is null)
        {
            return false;
        }

        var leftNormalized = left
            .Distinct(StringComparer.Ordinal)
            .OrderBy(static x => x, StringComparer.Ordinal)
            .ToArray();
        var rightNormalized = right
            .Distinct(StringComparer.Ordinal)
            .OrderBy(static x => x, StringComparer.Ordinal)
            .ToArray();

        if (leftNormalized.Length != rightNormalized.Length)
        {
            return false;
        }

        for (var i = 0; i < leftNormalized.Length; i++)
        {
            if (!string.Equals(leftNormalized[i], rightNormalized[i], StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private static string FormatTypes(IReadOnlyList<string>? values)
    {
        if (values is null)
        {
            return "null";
        }

        if (values.Count == 0)
        {
            return "[]";
        }

        var normalized = values
            .Distinct(StringComparer.Ordinal)
            .OrderBy(static x => x, StringComparer.Ordinal);
        return "[" + string.Join(", ", normalized) + "]";
    }

    private sealed class WebhookPaths
    {
        public string RawSchemaPath { get; set; } = string.Empty;
        public string RawDocsPath { get; set; } = string.Empty;
        public string RawLanguageServicesPath { get; set; } = string.Empty;
        public string ParsedSchemaPath { get; set; } = string.Empty;
        public string ParsedDocsPath { get; set; } = string.Empty;
        public string ParsedLanguageServicesPath { get; set; } = string.Empty;
        public string SupplementalActivityTypesPath { get; set; } = string.Empty;
        public string MergedSnapshotPath { get; set; } = string.Empty;
        public string LanguageServicesDriftReportPath { get; set; } = string.Empty;
    }

    private sealed class SupplementalActivityTypesSnapshot
    {
        public List<SupplementalActivityTypesEvent> Events { get; set; } = [];
    }

    private sealed class SupplementalActivityTypesEvent
    {
        public string Name { get; set; } = string.Empty;
        public List<string> ActivityTypes { get; set; } = [];
    }

    private sealed class ParsedSchemaSnapshot
    {
        public int SchemaVersion { get; set; }
        public string Source { get; set; } = string.Empty;
        public List<RawSourceRef>? RawSources { get; set; }
        public List<ParsedWebhookEvent> Events { get; set; } = [];
    }

    private sealed class ParsedDocsSnapshot
    {
        public int SchemaVersion { get; set; }
        public string Source { get; set; } = string.Empty;
        public List<RawSourceRef>? RawSources { get; set; }
        public List<ParsedDocsWebhookEvent> Events { get; set; } = [];
    }

    private sealed class ParsedWebhookEvent
    {
        public string Name { get; set; } = string.Empty;
        public List<string>? ActivityTypes { get; set; }
    }

    private sealed class ParsedDocsWebhookEvent
    {
        public string Name { get; set; } = string.Empty;
        public bool HasParseableActivityTypes { get; set; }
        public List<string>? ActivityTypes { get; set; }
    }
}
