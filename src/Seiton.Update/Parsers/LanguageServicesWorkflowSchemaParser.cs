using System.Text.Json;
using Seiton.Update.Model;

namespace Seiton.Update.Parsers;

/// <summary>
/// Reads event activity types from the actions/languageservices workflow schema (<c>workflow-v1.0.json</c>).
/// The result feeds the drift report only. It is not merged into the canonical snapshot.
/// </summary>
internal static class LanguageServicesWorkflowSchemaParser
{
    private const string EventMappingDefinition = "on-mapping-strict";

    // Schema shape:
    //   definitions["on-mapping-strict"].mapping.properties : event name -> definition name
    //   event definition   : { "one-of": ["null", "<x>-mapping"] } | { "null": {} } | { "sequence": ... }
    //   mapping definition : { "mapping": { "properties": { "types": "<activity definition>" } } }
    //   activity definition: "one-of" / "sequence.item-type" chains that end in { "allowed-values": [...] }
    //
    // Result per event:
    //   no "types" property          => empty list
    //   "types" with allowed values  => those values
    //   "types" with no allowed list => null (unconstrained, e.g. repository_dispatch)
    public static IReadOnlyList<WebhookEventModel> ParseEvents(string schemaJson)
    {
        using var doc = JsonDocument.Parse(schemaJson);

        if (!doc.RootElement.TryGetProperty("definitions", out var definitions)
            || !TryGetMappingProperties(definitions, EventMappingDefinition, out var eventProperties))
        {
            throw new InvalidDataException(
                $"Cannot locate definitions.{EventMappingDefinition}.mapping.properties in the languageservices workflow schema.");
        }

        var events = new List<WebhookEventModel>();
        foreach (var property in eventProperties.EnumerateObject())
        {
            var definitionName = property.Value.ValueKind == JsonValueKind.String ? property.Value.GetString() : null;
            if (definitionName is null || !definitions.TryGetProperty(definitionName, out _))
            {
                throw new InvalidDataException(
                    $"Event '{property.Name}' does not reference a known definition in the languageservices workflow schema.");
            }

            var typesDefinition = FindTypesDefinition(definitions, definitionName, new HashSet<string>(StringComparer.Ordinal));
            if (typesDefinition is null)
            {
                events.Add(WebhookEventModel.Create(property.Name, []));
                continue;
            }

            var values = new SortedSet<string>(StringComparer.Ordinal);
            CollectAllowedValues(definitions, typesDefinition, new HashSet<string>(StringComparer.Ordinal), values);
            events.Add(WebhookEventModel.Create(property.Name, values.Count == 0 ? null : values.ToArray()));
        }

        return events.OrderBy(static x => x.Name, StringComparer.Ordinal).ToArray();
    }

    private static string? FindTypesDefinition(JsonElement definitions, string definitionName, HashSet<string> visited)
    {
        // Built-in types ("null", "string", ...) have no entry under definitions.
        if (!visited.Add(definitionName) || !definitions.TryGetProperty(definitionName, out var definition))
        {
            return null;
        }

        if (TryGetMappingProperties(definitions, definitionName, out var properties))
        {
            return properties.TryGetProperty("types", out var types) && types.ValueKind == JsonValueKind.String
                ? types.GetString()
                : null;
        }

        if (definition.TryGetProperty("one-of", out var oneOf) && oneOf.ValueKind == JsonValueKind.Array)
        {
            foreach (var option in oneOf.EnumerateArray())
            {
                if (option.ValueKind == JsonValueKind.String
                    && FindTypesDefinition(definitions, option.GetString()!, visited) is { } found)
                {
                    return found;
                }
            }
        }

        return null;
    }

    private static void CollectAllowedValues(JsonElement definitions, string definitionName, HashSet<string> visited, SortedSet<string> values)
    {
        if (!visited.Add(definitionName) || !definitions.TryGetProperty(definitionName, out var definition))
        {
            return;
        }

        if (definition.TryGetProperty("allowed-values", out var allowedValues) && allowedValues.ValueKind == JsonValueKind.Array)
        {
            foreach (var value in allowedValues.EnumerateArray())
            {
                if (value.ValueKind == JsonValueKind.String)
                {
                    values.Add(value.GetString()!);
                }
            }
        }

        if (definition.TryGetProperty("one-of", out var oneOf) && oneOf.ValueKind == JsonValueKind.Array)
        {
            foreach (var option in oneOf.EnumerateArray())
            {
                if (option.ValueKind == JsonValueKind.String)
                {
                    CollectAllowedValues(definitions, option.GetString()!, visited, values);
                }
            }
        }

        if (definition.TryGetProperty("sequence", out var sequence)
            && sequence.ValueKind == JsonValueKind.Object
            && sequence.TryGetProperty("item-type", out var itemType)
            && itemType.ValueKind == JsonValueKind.String)
        {
            CollectAllowedValues(definitions, itemType.GetString()!, visited, values);
        }
    }

    private static bool TryGetMappingProperties(JsonElement definitions, string definitionName, out JsonElement properties)
    {
        properties = default;
        return definitions.TryGetProperty(definitionName, out var definition)
            && definition.ValueKind == JsonValueKind.Object
            && definition.TryGetProperty("mapping", out var mapping)
            && mapping.ValueKind == JsonValueKind.Object
            && mapping.TryGetProperty("properties", out properties)
            && properties.ValueKind == JsonValueKind.Object;
    }
}
