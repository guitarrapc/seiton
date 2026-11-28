using System.Text;
using Seiton.Core.Generated;
using Seiton.Core.Parsing;

namespace Seiton.Core.Tests;

// `cache-mode` (parser spec §2.17): valid at workflow level and on any job, literal values only.
public sealed partial class ParserTests
{
    [Test]
    [Arguments("read")]
    [Arguments("write")]
    [Arguments("write-only")]
    [Arguments("none")]
    public async Task Parse_WorkflowCacheMode_ValidLiteral_PopulatesAst(string value)
    {
        var yaml = $$"""
        on: push
        cache-mode: {{value}}
        jobs:
          build:
            runs-on: ubuntu-latest
            steps:
              - run: echo ok
        """;

        using var result = ParseWorkflow(yaml);

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Workflow.CacheMode.HasValue).IsTrue();
        await Assert.That(result.Workflow.CacheMode.Decode()).IsEqualTo(value);
    }

    [Test]
    [Arguments("read")]
    [Arguments("write")]
    [Arguments("write-only")]
    [Arguments("none")]
    public async Task Parse_JobCacheMode_ValidLiteral_PopulatesAstAndKeepsFollowingKeys(string value)
    {
        var yaml = $$"""
        on: push
        jobs:
          build:
            runs-on: ubuntu-latest
            cache-mode: {{value}}
            timeout-minutes: 10
            steps:
              - run: echo ok
        """;

        using var result = ParseWorkflow(yaml);
        result.Workflow.Jobs.TryGetValue("build"u8, out var job);

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(job.CacheMode.Decode()).IsEqualTo(value);
        await Assert.That(job.TimeoutMinutes.HasValue).IsTrue();
        await Assert.That(job.Steps.Count).IsEqualTo(1);
    }

    [Test]
    public async Task Parse_ReusableWorkflowCallJobCacheMode_IsAccepted()
    {
        var yaml = """
        on: push
        jobs:
          call:
            uses: octo/repo/.github/workflows/build.yml@v1
            cache-mode: none
            with:
              target: prod
        """;

        using var result = ParseWorkflow(yaml);
        result.Workflow.Jobs.TryGetValue("call"u8, out var job);

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(job.CacheMode.Decode()).IsEqualTo("none");
        await Assert.That(job.WorkflowCall.HasValue).IsTrue();
    }

    [Test]
    public async Task Parse_CacheModeAbsent_FieldsAreEmpty()
    {
        var yaml = """
        on: push
        jobs:
          build:
            runs-on: ubuntu-latest
            steps:
              - run: echo ok
        """;

        using var result = ParseWorkflow(yaml);
        result.Workflow.Jobs.TryGetValue("build"u8, out var job);

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Workflow.CacheMode.HasValue).IsFalse();
        await Assert.That(job.CacheMode.HasValue).IsFalse();
    }

    [Test]
    public async Task Parse_JobCacheMode_OverridesWorkflowValueIndependently()
    {
        var yaml = """
        on: push
        cache-mode: read
        jobs:
          build:
            runs-on: ubuntu-latest
            cache-mode: write
            steps:
              - run: echo ok
          test:
            runs-on: ubuntu-latest
            steps:
              - run: echo ok
        """;

        using var result = ParseWorkflow(yaml);
        result.Workflow.Jobs.TryGetValue("build"u8, out var build);
        result.Workflow.Jobs.TryGetValue("test"u8, out var test);

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.Workflow.CacheMode.Decode()).IsEqualTo("read");
        await Assert.That(build.CacheMode.Decode()).IsEqualTo("write");
        await Assert.That(test.CacheMode.HasValue).IsFalse();
    }

    [Test]
    [Arguments("readwrite")]
    [Arguments("Read")]
    [Arguments("WRITE")]
    [Arguments("write_only")]
    [Arguments("true")]
    [Arguments("1")]
    [Arguments("${{ inputs.mode }}")]
    [Arguments("${{ 'read' }}")]
    public async Task Parse_WorkflowCacheMode_InvalidValue_ReportsSingleError(string value)
    {
        var yaml = $$"""
        on: push
        cache-mode: {{value}}
        jobs:
          build:
            runs-on: ubuntu-latest
            steps:
              - run: echo ok
        """;

        using var result = ParseWorkflow(yaml);

        await Assert.That(result.Diagnostics.Count).IsEqualTo(1);
        await Assert.That(result.Diagnostics[0].Message)
            .IsEqualTo($"workflow cache-mode '{value}' is invalid; must be one of read, write, write-only, none");
        await Assert.That(result.Diagnostics[0].Location.StartLine).IsEqualTo(2);
        await Assert.That(result.Diagnostics[0].Location.StartColumn).IsEqualTo(13);
        await Assert.That(result.Workflow.CacheMode.HasValue).IsTrue();
    }

    [Test]
    [Arguments("readwrite")]
    [Arguments("Read")]
    [Arguments("${{ matrix.mode }}")]
    public async Task Parse_JobCacheMode_InvalidValue_ReportsSingleErrorWithJobPath(string value)
    {
        var yaml = $$"""
        on: push
        jobs:
          build:
            runs-on: ubuntu-latest
            cache-mode: {{value}}
            timeout-minutes: 10
            steps:
              - run: echo ok
        """;

        using var result = ParseWorkflow(yaml);
        result.Workflow.Jobs.TryGetValue("build"u8, out var job);

        await Assert.That(result.Diagnostics.Count).IsEqualTo(1);
        await Assert.That(result.Diagnostics[0].Message)
            .IsEqualTo($"jobs.'build'.cache-mode '{value}' is invalid; must be one of read, write, write-only, none");
        await Assert.That(result.Diagnostics[0].Location.StartLine).IsEqualTo(5);
        await Assert.That(job.Steps.Count).IsEqualTo(1);
    }

    [Test]
    [Arguments("cache-mode:")]
    [Arguments("cache-mode: ''")]
    public async Task Parse_WorkflowCacheMode_Empty_ReportsInvalidValue(string line)
    {
        var yaml = $$"""
        on: push
        {{line}}
        jobs:
          build:
            runs-on: ubuntu-latest
            steps:
              - run: echo ok
        """;

        using var result = ParseWorkflow(yaml);

        await Assert.That(result.Diagnostics.Count).IsEqualTo(1);
        await Assert.That(result.Diagnostics[0].Message)
            .IsEqualTo("workflow cache-mode '' is invalid; must be one of read, write, write-only, none");
    }

    [Test]
    [Arguments("[read]")]
    [Arguments("{ mode: read }")]
    public async Task Parse_CacheMode_NonScalar_ReportsMustBeString(string value)
    {
        var yaml = $$"""
        on: push
        cache-mode: {{value}}
        jobs:
          build:
            runs-on: ubuntu-latest
            cache-mode: {{value}}
            steps:
              - run: echo ok
        """;

        using var result = ParseWorkflow(yaml);
        result.Workflow.Jobs.TryGetValue("build"u8, out var job);

        await Assert.That(result.Diagnostics.Count).IsEqualTo(2);
        await Assert.That(result.Diagnostics[0].Message).IsEqualTo("workflow cache-mode must be string");
        await Assert.That(result.Diagnostics[1].Message).IsEqualTo("jobs.'build'.cache-mode must be string");
        await Assert.That(result.Workflow.CacheMode.HasValue).IsFalse();
        await Assert.That(job.CacheMode.HasValue).IsFalse();
        await Assert.That(job.Steps.Count).IsEqualTo(1);
    }

    [Test]
    public async Task Parse_CacheMode_Duplicated_ReportsDuplicateKey()
    {
        var yaml = """
        on: push
        cache-mode: read
        cache-mode: write
        jobs:
          build:
            runs-on: ubuntu-latest
            cache-mode: read
            cache-mode: write
            steps:
              - run: echo ok
        """;

        using var result = ParseWorkflow(yaml);
        result.Workflow.Jobs.TryGetValue("build"u8, out var job);

        await Assert.That(result.Diagnostics.Count).IsEqualTo(2);
        await Assert.That(result.Diagnostics[0].Message).IsEqualTo("workflow contains duplicate key: cache-mode");
        await Assert.That(result.Diagnostics[1].Message)
            .IsEqualTo("key \"cache-mode\" is duplicated in \"build\" job. previously defined at line:7,col:5");
        await Assert.That(result.Workflow.CacheMode.Decode()).IsEqualTo("read");
        await Assert.That(job.CacheMode.Decode()).IsEqualTo("read");
    }

    [Test]
    public async Task Parse_ActionMetadata_CacheModeAtRoot_IsUnexpectedKey()
    {
        var yaml = """
        name: sample
        description: sample action
        cache-mode: read
        runs:
          using: composite
          steps:
            - run: echo ok
              shell: bash
        """;

        var result = WorkflowParser.Parse(Encoding.UTF8.GetBytes(yaml.Replace("\r\n", "\n")), "action.yml");
        try
        {
            await Assert.That(result.Diagnostics.Count).IsEqualTo(1);
            await Assert.That(result.Diagnostics[0].Message)
                .Contains("unexpected key \"cache-mode\" at action metadata top level.");
        }
        finally
        {
            result.Dispose();
        }
    }

    // A job key that the generated table recognizes must always have its value consumed.
    // Otherwise the value is read as the next key and one line produces unrelated errors.
    [Test]
    public async Task Parse_EveryGeneratedJobKey_ConsumesItsValue()
    {
        for (var ordinal = 0; ordinal < ExpectedKeys.JobMappingKeyTable.KeyCount; ordinal++)
        {
            var key = Encoding.UTF8.GetString(ExpectedKeys.JobMappingKeyTable.Utf8Key(ordinal));
            var yaml = $$"""
            on: push
            jobs:
              build:
                {{key}}: zzz-sentinel
                name: after
            """;

            using var result = ParseWorkflow(yaml);
            result.Workflow.Jobs.TryGetValue("build"u8, out var job);

            var misreadAsKey = result.Diagnostics.Any(static d =>
                d.Message.Contains("unexpected key \"zzz-sentinel\"", StringComparison.Ordinal));
            await Assert.That(misreadAsKey).IsFalse().Because($"value of job key '{key}' must be consumed");
            if (key != "name")
            {
                await Assert.That(job.Name.Decode()).IsEqualTo("after").Because($"key after '{key}' must still be parsed");
            }
        }
    }
}
