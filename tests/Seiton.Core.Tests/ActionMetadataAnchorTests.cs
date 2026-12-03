using System.Text;
using Seiton.Core.Linting;
using Seiton.Core.Parsing;

namespace Seiton.Core.Tests;

/// <summary>The runner rejects each anchor in an action metadata file, whether it is used or not. Workflows may have anchors.</summary>
public sealed class ActionMetadataAnchorTests
{
    private const string Message = "is not allowed in action metadata. the runner does not support YAML anchors there";
    private const string Blanks17 = "                 ";
    private const string Blanks33 = Blanks17 + "                ";

    // A marker «name» is before each anchor that is expected, and is removed from the document.
    [Test]
    [Arguments("scalar", """
        name: a
        description: «d»&d x
        author: *d
        runs: {using: composite, steps: [{run: x, shell: bash}]}
        """)]
    [Arguments("scalar that is not used", """
        name: a
        description: «d»&d x
        runs: {using: composite, steps: [{run: x, shell: bash}]}
        """)]
    [Arguments("block scalar that is used in another step", """
        name: a
        description: a
        runs:
          using: composite
          steps:
            - uses: actions/cache/restore@v5
              with:
                path: «artifacts»&artifacts |
                  a
                  b
                key: k
            - uses: actions/cache/save@v5
              with:
                path: *artifacts
                key: k
        """)]
    [Arguments("quoted scalar", """
        name: a
        description: «d»&d "x &y z"
        runs: {using: composite, steps: [{run: x, shell: bash}]}
        """)]
    [Arguments("mapping", """
        name: a
        description: a
        inputs:
          foo: «i»&i
            description: x
          bar: *i
        runs: {using: composite, steps: [{run: x, shell: bash}]}
        """)]
    [Arguments("sequence", """
        name: a
        description: a
        runs:
          using: docker
          image: Dockerfile
          args: «a»&a
            - x
        """)]
    [Arguments("step", """
        name: a
        description: a
        runs:
          using: composite
          steps:
            - «s»&s
              run: x
              shell: bash
            - *s
        """)]
    [Arguments("root", """
        «r»&r
        name: a
        description: a
        runs: {using: composite, steps: [{run: x, shell: bash}]}
        """)]
    [Arguments("key", """
        name: a
        «k»&k description: a
        runs: {using: composite, steps: [{run: x, shell: bash}]}
        """)]
    [Arguments("null", """
        name: a
        description: a
        author: «n»&n
        runs: {using: composite, steps: [{run: x, shell: bash}]}
        """)]
    [Arguments("in an unknown key", """
        name: a
        description: a
        foo: «m»&m {bar: [«s»&s x]}
        runs: {using: composite, steps: [{run: x, shell: bash}]}
        """)]
    [Arguments("in a duplicate key", """
        name: a
        description: a
        description: «d»&d a
        runs: {using: composite, steps: [{run: x, shell: bash}]}
        """)]
    [Arguments("nested", """
        name: a
        description: a
        inputs: «i»&i
          foo: «f»&f
            description: «d»&d x
          bar: *f
        runs: {using: composite, steps: [{run: *d , shell: bash}]}
        """)]
    [Arguments("nested in flow", """
        name: a
        description: a
        inputs: «i»&i {foo: «f»&f {description: «d»&d x}}
        runs: {using: composite, steps: [{run: x, shell: bash}]}
        """)]
    [Arguments("defined twice", """
        name: «d»&d a
        description: «d»&d a
        author: *d
        runs: {using: composite, steps: [{run: x, shell: bash}]}
        """)]
    [Arguments("a name that starts with another name", """
        name: a
        description: a
        foo: «ab»&ab [«a»&a x, «abc»&abc y]
        runs: {using: composite, steps: [{run: x, shell: bash}]}
        """)]
    [Arguments("the same name for a node and its first child", """
        name: a
        description: a
        foo: «a»&a [«a»&a [«a»&a x]]
        runs: {using: composite, steps: [{run: x, shell: bash}]}
        """)]
    [Arguments("behind a comment with the same name", """
        name: a
        description: a
        foo: # not &f
          # and not &f
          «f»&f
          bar: baz
        runs: {using: composite, steps: [{run: x, shell: bash}]}
        """)]
    [Arguments("behind a comment right after a flow indicator", """
        name: a
        description: a
        foo: [x,# &f
          «f»&f y]
        runs: {using: composite, steps: [{run: x, shell: bash}]}
        """)]
    [Arguments("behind a comment right after a closing quote", """
        name: a
        description: a
        foo:
          - "x"# &f
          - «f»&f y
        runs: {using: composite, steps: [{run: x, shell: bash}]}
        """)]
    [Arguments("behind a comment right after an empty quoted scalar", """
        name: a
        description: a
        foo:
          - ""# &f
          - ''# &f
          - «f»&f y
        runs: {using: composite, steps: [{run: x, shell: bash}]}
        """)]
    [Arguments("behind a comment right after an empty block scalar", """
        name: a
        description: a
        foo:
          - |# &f
          - >-# &f
          - «f»&f y
        runs: {using: composite, steps: [{run: x, shell: bash}]}
        """)]
    [Arguments("behind a comment right after the colon of a quoted key", """
        name: a
        description: a
        foo: {"k":# &f
          «f»&f y}
        runs: {using: composite, steps: [{run: x, shell: bash}]}
        """)]
    [Arguments("behind text with the same name", """
        name: &d a
        description: a b &d c
        author: "&e"
        foo: ['&e ', «e»&e x]
        runs: {using: composite, steps: [{run: "a &e", shell: bash}]}
        """, "1:7 d")]
    [Arguments("tag with a number sign", """
        name: a
        description: !foo#bar «d»&d a
        runs: {using: composite, steps: [{run: x, shell: bash}]}
        """)]
    [Arguments("verbatim tag with a flow indicator and a number sign", """
        name: a
        description: !<x,#y> «d»&d a
        runs: {using: composite, steps: [{run: x, shell: bash}]}
        """)]
    [Arguments("tag that holds the anchor text", """
        name: a
        description: !x&d «d»&d a
        runs: {using: composite, steps: [{run: x, shell: bash}]}
        """)]
    [Arguments("tag that ends at a flow indicator", """
        name: a
        description: a
        foo: [!t,«f»&f x]
        runs: {using: composite, steps: [{run: x, shell: bash}]}
        """)]
    [Arguments("behind a value with escapes after a verbatim tag with a flow indicator", """
        name: a
        description: a
        foo: [!<a,b> "x\ty#z", «f»&f w]
        bar: [!<a,b> "x\t!<y", «g»&g w]
        runs: {using: composite, steps: [{run: x, shell: bash}]}
        """)]
    [Arguments("root behind a directive that holds the anchor text", """
        %TAG !e! tag:e.com,2000:&r
        --- «r»&r
        name: a
        description: a
        runs: {using: composite, steps: [{run: x, shell: bash}]}
        """)]
    [Arguments("root behind a second directive that holds the anchor text", """
        %YAML 1.2
        %TAG !e! tag:e.com,2000:&r
        --- «r»&r
        name: a
        description: a
        runs: {using: composite, steps: [{run: x, shell: bash}]}
        """)]
    [Arguments("root behind a byte order mark and a directive that holds the anchor text",
        "﻿%TAG !e! tag:e.com,2000:&r\n--- «r»&r\nname: a\ndescription: a\nruns: {using: composite, steps: [{run: x, shell: bash}]}\n")]
    // The YAML parser drops the blanks after the first word of a line that follows an escaped line break and starts at
    // column 0, so the quoted scalar is not found, and its text stays in the search for the anchor.
    [Arguments("behind a scalar that is not found and has a line that starts with a percent sign", """
        {name: a, description: a, author: ["a\
        %b c", «f»&f w], runs: {using: composite, steps: [{run: x, shell: bash}]}}
        """)]
    [Arguments("behind a scalar that is not found and has a verbatim tag indicator", """
        {name: a, description: a, author: ["a\
        x!<b c", «f»&f w], runs: {using: composite, steps: [{run: x, shell: bash}]}}
        """)]
    // The YAML parser decodes the runs of blanks in these scalars to NUL bytes and a blank. The number sign is in the text
    // of the scalar.
    [Arguments("behind a value with a long run of blanks",
        "name: a\ndescription: a\nfoo: [x" + Blanks17 + "y#z, «f»&f w]\nbar: [\"x" + Blanks33 + "y#z\", «g»&g w]\nruns: {using: composite, steps: [{run: x, shell: bash}]}\n")]
    [Arguments("tag before and after", """
        name: a
        description: !!str «d»&d a
        author: «e»&e !!str b
        runs: {using: composite, steps: [{run: x, shell: bash}]}
        """)]
    [Arguments("behind characters of more than one byte", """
        name: あ
        description: {"あ&d": «d»&d い}
        runs: {using: composite, steps: [{run: x, shell: bash}]}
        """)]
    public async Task Parse_AnchorInActionMetadata_IsReported(string name, string marked, string? first = null)
    {
        _ = name;
        foreach (var lineEnd in (string[])["\n", "\r\n"])
        {
            var yaml = ReadMarkers(marked, lineEnd, out var expected);
            if (first is not null)
            {
                expected.Insert(0, first);
            }

            using var result = WorkflowParser.Parse(Encoding.UTF8.GetBytes(yaml), "action.yml");

            await Assert.That(result.HasFatalError).IsFalse();
            await Assert.That(AnchorErrors(result)).IsEquivalentTo(expected.Select(x => (x[..x.IndexOf(' ')], x[(x.IndexOf(' ') + 1)..])));
            await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("is defined but not used", StringComparison.Ordinal))).IsFalse();
        }
    }

    [Test]
    public async Task Parse_ManyAnchorsInActionMetadata_AreAllReported()
    {
        var inputs = string.Concat(Enumerable.Range(0, 100).Select(i => $"  i{i}: &a{i} {{description: x}}\n"));
        var yaml = $"name: a\ndescription: a\ninputs:\n{inputs}runs: {{using: composite, steps: [{{run: x, shell: bash}}]}}\n";

        using var result = WorkflowParser.Parse(Encoding.UTF8.GetBytes(yaml), "action.yml");

        await Assert.That(AnchorErrors(result)).IsEquivalentTo(Enumerable.Range(0, 100).Select(i => ($"{i + 4}:{6 + i.ToString().Length}", $"a{i}")));
    }

    [Test]
    [Arguments("action.yaml")]
    [Arguments(".github/actions/a/action.yml")]
    [Arguments("unknown.yml")]
    public async Task Parse_AnchorInActionMetadata_IsReportedForEachPath(string path)
    {
        using var result = WorkflowParser.Parse("name: &d a\ndescription: *d\nruns: {using: composite, steps: [{run: x, shell: bash}]}\n"u8.ToArray(), path);

        await Assert.That(AnchorErrors(result)).IsEquivalentTo([("1:7", "d")]);
    }

    [Test]
    [Arguments("only text", "action.yml", """
        name: a &b c
        description: "&d"
        author: '&e'
        # &f
        runs:
          using: composite
          steps:
            - run: sleep 1 & echo a && echo &b
              shell: bash
            - run: |
                &g
                a &h
              shell: bash
        """)]
    [Arguments("workflow", ".github/workflows/a.yml", """
        on: push
        jobs:
          d: &j
            runs-on: ubuntu-24.04
            steps: [{run: x}]
          e: *j
        """)]
    [Arguments("workflow without a path hint", "unknown.yml", """
        on: push
        env: &e {A: b}
        jobs:
          d:
            runs-on: ubuntu-24.04
            env: *e
            steps: [{run: x}]
        """)]
    public async Task Parse_OtherDocument_IsNotReported(string name, string path, string yaml)
    {
        _ = name;
        using var result = WorkflowParser.Parse(Encoding.UTF8.GetBytes(yaml), path);

        await Assert.That(result.Diagnostics.Select(x => x.Message)).IsEmpty();
    }

    [Test]
    public async Task Parse_AnchorOnRootOfWorkflow_IsNotReported()
    {
        using var result = WorkflowParser.Parse("&r\non: push\njobs:\n  d: {runs-on: ubuntu-24.04, steps: [{run: x}]}\n"u8.ToArray(), "wf.yml");

        await Assert.That(result.Diagnostics.Select(x => x.Message)).IsEmpty();
    }

    // The root decides, and this one is read as a workflow.
    [Test]
    public async Task Parse_WorkflowInActionPath_IsNotReported()
    {
        using var result = WorkflowParser.Parse("on: push\njobs:\n  d: &j {runs-on: ubuntu-24.04, steps: [{run: x}]}\n  e: *j\n"u8.ToArray(), "action.yml");

        await Assert.That(result.Diagnostics.Select(x => x.Message)).IsEquivalentTo(["path hint suggests action-metadata but root structure indicates workflow"]);
    }

    [Test]
    public async Task Parse_UnusedAnchorInWorkflow_IsStillAWarning()
    {
        using var result = WorkflowParser.Parse("on: push\njobs:\n  d: &j {runs-on: ubuntu-24.04, steps: [{run: x}]}\n"u8.ToArray(), "wf.yml");

        await Assert.That(result.Diagnostics.Select(x => (x.Severity, x.Message))).IsEquivalentTo([(DiagnosticSeverity.Warning, "anchor \"j\" is defined but not used")]);
    }

    [Test]
    public async Task Check_AnchorInActionMetadata_IsAnErrorAtTheAnchor()
    {
        var engine = new LintEngine();

        using var result = engine.Check("name: a\ndescription: &d x\nauthor: *d\nruns: {using: composite, steps: [{run: x, shell: bash}]}\n"u8.ToArray(), "action.yml");

        var error = result.Diagnostics.Single(x => x.Message.Contains("anchor", StringComparison.Ordinal));
        await Assert.That(error.Severity).IsEqualTo(DiagnosticSeverity.Error);
        await Assert.That(error.FilePath).IsEqualTo("action.yml");
        await Assert.That(error.Message).IsEqualTo($"anchor \"d\" {Message}");
        await Assert.That((error.Location.StartLine, error.Location.StartColumn, error.Location.Start)).IsEqualTo((2, 14, 21));
    }

    private static List<(string Position, string Name)> AnchorErrors(ParseResult result)
    {
        var errors = new List<(string, string)>();
        foreach (var diagnostic in result.Diagnostics)
        {
            if (diagnostic.Severity == DiagnosticSeverity.Error && diagnostic.Message.EndsWith(Message, StringComparison.Ordinal))
            {
                errors.Add(($"{diagnostic.Location.StartLine}:{diagnostic.Location.StartColumn}", diagnostic.Message.Split('"')[1]));
            }
        }

        return errors;
    }

    /// <summary>Removes the markers, and returns "line:column name" for each. The column counts bytes, as everywhere in the parser.</summary>
    private static string ReadMarkers(string marked, string lineEnd, out List<string> expected)
    {
        expected = [];
        var text = new StringBuilder();
        int line = 1, column = 1;
        var source = marked.ReplaceLineEndings("\n") + "\n";
        for (var i = 0; i < source.Length; i++)
        {
            if (source[i] == '«')
            {
                var end = source.IndexOf('»', i);
                expected.Add($"{line}:{column} {source[(i + 1)..end]}");
                i = end;
                continue;
            }

            if (source[i] == '\n')
            {
                text.Append(lineEnd);
                line++;
                column = 1;
                continue;
            }

            text.Append(source[i]);
            column += Encoding.UTF8.GetByteCount(source, i, 1);
        }

        return text.ToString();
    }
}
