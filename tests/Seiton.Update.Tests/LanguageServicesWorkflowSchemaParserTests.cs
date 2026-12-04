using Seiton.Update.Parsers;

namespace Seiton.Update.Tests;

/// <summary>
/// Tests for reading event activity types from the actions/languageservices workflow schema
/// (<c>workflow-v1.0.json</c>). The schema is the source of the drift report only.
/// </summary>
public sealed class LanguageServicesWorkflowSchemaParserTests
{
    private const string Schema = """
    {
      "version": "workflow-v1.0",
      "definitions": {
        "on-mapping-strict": {
          "mapping": {
            "properties": {
              "pull_request": "pull-request",
              "fork": "fork",
              "push": "push",
              "repository_dispatch": "repository-dispatch",
              "watch": "watch"
            }
          }
        },
        "pull-request": { "one-of": ["null", "pull-request-mapping"] },
        "pull-request-mapping": {
          "mapping": { "properties": { "types": "pull-request-activity", "branches": "event-branches" } }
        },
        "pull-request-activity": { "one-of": ["pull-request-activity-type", "pull-request-activity-types"] },
        "pull-request-activity-types": { "sequence": { "item-type": "pull-request-activity-type" } },
        "pull-request-activity-type": { "allowed-values": ["opened", "stacked", "closed"] },
        "fork": { "null": {} },
        "push": { "one-of": ["null", "push-mapping"] },
        "push-mapping": { "mapping": { "properties": { "branches": "event-branches" } } },
        "repository-dispatch": { "one-of": ["null", "repository-dispatch-mapping"] },
        "repository-dispatch-mapping": { "mapping": { "properties": { "types": "sequence-of-non-empty-string" } } },
        "sequence-of-non-empty-string": { "sequence": { "item-type": "non-empty-string" } },
        "non-empty-string": { "string": { "require-non-empty": true } },
        "watch": { "one-of": ["null", "watch-mapping"] },
        "watch-mapping": { "mapping": { "properties": { "types": "watch-activity-type" } } },
        "watch-activity-type": { "allowed-values": ["started"] },
        "event-branches": { "sequence": { "item-type": "non-empty-string" } }
      }
    }
    """;

    [Test]
    public async Task ParseEvents_TypesBehindOneOfAndSequence_ReturnsAllowedValuesSorted()
    {
        var events = LanguageServicesWorkflowSchemaParser.ParseEvents(Schema);
        var pullRequest = events.Single(static x => x.Name == "pull_request");

        await Assert.That(string.Join(',', pullRequest.ActivityTypes!)).IsEqualTo("closed,opened,stacked");
    }

    [Test]
    public async Task ParseEvents_TypesReferenceAllowedValuesDirectly_ReturnsValues()
    {
        var events = LanguageServicesWorkflowSchemaParser.ParseEvents(Schema);
        var watch = events.Single(static x => x.Name == "watch");

        await Assert.That(string.Join(',', watch.ActivityTypes!)).IsEqualTo("started");
    }

    [Test]
    [Arguments("fork")]
    [Arguments("push")]
    public async Task ParseEvents_EventWithoutTypesProperty_ReturnsEmptyList(string eventName)
    {
        var events = LanguageServicesWorkflowSchemaParser.ParseEvents(Schema);
        var model = events.Single(x => x.Name == eventName);

        await Assert.That(model.ActivityTypes).IsNotNull();
        await Assert.That(model.ActivityTypes!.Count).IsEqualTo(0);
    }

    [Test]
    public async Task ParseEvents_TypesWithoutAllowedValues_ReturnsNull()
    {
        var events = LanguageServicesWorkflowSchemaParser.ParseEvents(Schema);
        var dispatch = events.Single(static x => x.Name == "repository_dispatch");

        await Assert.That(dispatch.ActivityTypes).IsNull();
    }

    [Test]
    public async Task ParseEvents_ReturnsEventsSortedByName()
    {
        var events = LanguageServicesWorkflowSchemaParser.ParseEvents(Schema);

        await Assert.That(string.Join(',', events.Select(static x => x.Name)))
            .IsEqualTo("fork,pull_request,push,repository_dispatch,watch");
    }

    [Test]
    public async Task ParseEvents_SelfReferencingDefinition_Terminates()
    {
        var schema = """
        {
          "definitions": {
            "on-mapping-strict": { "mapping": { "properties": { "loop": "loop" } } },
            "loop": { "one-of": ["loop", "loop-mapping"] },
            "loop-mapping": { "mapping": { "properties": { "types": "loop-activity" } } },
            "loop-activity": { "one-of": ["loop-activity", "loop-activity-type"] },
            "loop-activity-type": { "allowed-values": ["a"] }
          }
        }
        """;

        var events = LanguageServicesWorkflowSchemaParser.ParseEvents(schema);

        await Assert.That(string.Join(',', events.Single().ActivityTypes!)).IsEqualTo("a");
    }

    [Test]
    public async Task ParseEvents_MissingEventMapping_Throws()
    {
        var schema = """{ "definitions": { "on": { "one-of": ["string"] } } }""";

        await Assert.That(() => LanguageServicesWorkflowSchemaParser.ParseEvents(schema))
            .Throws<InvalidDataException>();
    }

    [Test]
    public async Task ParseEvents_EventReferencesUnknownDefinition_Throws()
    {
        var schema = """
        {
          "definitions": {
            "on-mapping-strict": { "mapping": { "properties": { "push": "push" } } }
          }
        }
        """;

        await Assert.That(() => LanguageServicesWorkflowSchemaParser.ParseEvents(schema))
            .Throws<InvalidDataException>();
    }
}
