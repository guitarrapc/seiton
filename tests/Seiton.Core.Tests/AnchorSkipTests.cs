using System.Buffers;
using System.Text;
using System.Text.RegularExpressions;
using Seiton.Core.Flow;
using Seiton.Core.Parsing;
using Seiton.Core.Parsing.Ast;

namespace Seiton.Core.Tests;

/// <summary>
/// The parser skips a node that it reports, for example an unknown key or a duplicate. Anchors and aliases must work as if
/// each alias were replaced by a copy of its node, also when a skipped node is in an anchor or holds an anchor or an alias.
/// </summary>
public sealed partial class AnchorSkipTests
{
    [Test]
    // A skipped node in an anchored node.
    [Arguments("duplicate key in an anchored mapping",
        """
        on: push
        env: &e
          A: v
          a: w
          C: x
        jobs:
          d:
            runs-on: ubuntu-24.04
            env: *e
            steps: [{run: x}]
        """,
        """
        on: push
        env:
          A: v
          a: w
          C: x
        jobs:
          d:
            runs-on: ubuntu-24.04
            env:
              A: v
              a: w
              C: x
            steps: [{run: x}]
        """)]
    [Arguments("duplicate key at the end of an anchored mapping",
        """
        on: push
        env: &e
          A: v
          a: [1, {b: c}]
        jobs:
          d:
            runs-on: ubuntu-24.04
            env: *e
            steps: [{run: x}]
        """,
        """
        on: push
        env:
          A: v
          a: [1, {b: c}]
        jobs:
          d:
            runs-on: ubuntu-24.04
            env:
              A: v
              a: [1, {b: c}]
            steps: [{run: x}]
        """)]
    [Arguments("unknown keys in an anchored step",
        """
        on: push
        jobs:
          d:
            runs-on: ubuntu-24.04
            steps:
              - &s
                run: x
                foo: y
                bar: {a: [b, c], d: e}
                name: z
              - *s
        """,
        """
        on: push
        jobs:
          d:
            runs-on: ubuntu-24.04
            steps:
              - run: x
                foo: y
                bar: {a: [b, c], d: e}
                name: z
              - run: x
                foo: y
                bar: {a: [b, c], d: e}
                name: z
        """)]
    [Arguments("unknown key in an anchored job, and in the anchored steps in it",
        """
        on: push
        jobs:
          d: &j
            runs-on: ubuntu-24.04
            foo: {a: b}
            steps: &s
              - run: x
                bar: [c]
                name: y
          e: *j
          f:
            runs-on: ubuntu-24.04
            steps: *s
        """,
        """
        on: push
        jobs:
          d:
            runs-on: ubuntu-24.04
            foo: {a: b}
            steps:
              - run: x
                bar: [c]
                name: y
          e:
            runs-on: ubuntu-24.04
            foo: {a: b}
            steps:
              - run: x
                bar: [c]
                name: y
          f:
            runs-on: ubuntu-24.04
            steps:
              - run: x
                bar: [c]
                name: y
        """)]
    // An anchor in a skipped node.
    [Arguments("anchors on the values of unknown keys",
        """
        x-env: &e
          A: b
        x-name: &n hello
        on: push
        jobs:
          d:
            name: *n
            runs-on: ubuntu-24.04
            env: *e
            steps: [{run: x}]
        """,
        """
        x-env:
          A: b
        x-name: hello
        on: push
        jobs:
          d:
            name: hello
            runs-on: ubuntu-24.04
            env:
              A: b
            steps: [{run: x}]
        """)]
    [Arguments("anchors in the value of an unknown key",
        """
        x-all:
          - &e
            A: b
          - &n hello
        on: push
        jobs:
          d:
            name: *n
            runs-on: ubuntu-24.04
            env: *e
            steps: [{run: x}]
        """,
        """
        x-all:
          - A: b
          - hello
        on: push
        jobs:
          d:
            name: hello
            runs-on: ubuntu-24.04
            env:
              A: b
            steps: [{run: x}]
        """)]
    [Arguments("anchors in an unknown key of an anchored job",
        """
        on: push
        jobs:
          d: &j
            runs-on: ubuntu-24.04
            foo: {a: &v b, m: &m {A: x}}
            steps: [{run: x}]
          e: *j
          f:
            name: *v
            runs-on: ubuntu-24.04
            env: *m
            steps: [{run: x}]
        """,
        """
        on: push
        jobs:
          d:
            runs-on: ubuntu-24.04
            foo: {a: b, m: {A: x}}
            steps: [{run: x}]
          e:
            runs-on: ubuntu-24.04
            foo: {a: b, m: {A: x}}
            steps: [{run: x}]
          f:
            name: b
            runs-on: ubuntu-24.04
            env: {A: x}
            steps: [{run: x}]
        """)]
    // An alias in a skipped node.
    [Arguments("aliases that are only used in unknown keys",
        """
        on:
          push:
            branches: [&a x, &b y]
        env: &e
          A: b
        foo: *a
        bar: *b
        baz: [*e, {c: *a}]
        jobs:
          d:
            runs-on: ubuntu-24.04
            steps: [{run: x}]
        """,
        """
        on:
          push:
            branches: [x, y]
        env:
          A: b
        foo: x
        bar: y
        baz: [{A: b}, {c: x}]
        jobs:
          d:
            runs-on: ubuntu-24.04
            steps: [{run: x}]
        """)]
    [Arguments("aliases in unknown and duplicate keys of an anchored job",
        """
        on: push
        env: &e
          A: &n b
        jobs:
          d: &j
            runs-on: ubuntu-24.04
            foo: *e
            env:
              B: c
              b: *n
              C: *n
            bar: [*n, *e]
            steps: [{run: x}]
          e: *j
        """,
        """
        on: push
        env:
          A: b
        jobs:
          d:
            runs-on: ubuntu-24.04
            foo:
              A: b
            env:
              B: c
              b: b
              C: b
            bar: [b, {A: b}]
            steps: [{run: x}]
          e:
            runs-on: ubuntu-24.04
            foo:
              A: b
            env:
              B: c
              b: b
              C: b
            bar: [b, {A: b}]
            steps: [{run: x}]
        """)]
    [Arguments("skipped aliases that follow each other",
        """
        on: push
        env:
          A: &n x
        jobs:
          d:
            runs-on: ubuntu-24.04
            steps:
              - &s {run: x}
              - *n
              - *s
              - *n
              - *n
              - *s
        """,
        """
        on: push
        env:
          A: x
        jobs:
          d:
            runs-on: ubuntu-24.04
            steps:
              - {run: x}
              - x
              - {run: x}
              - x
              - x
              - {run: x}
        """)]
    [Arguments("anchor on the key behind a skipped node",
        """
        on: push
        jobs:
          d:
            foo: x
            &k runs-on: ubuntu-24.04
            name: *k
            steps: [{run: x}]
        """,
        """
        on: push
        jobs:
          d:
            foo: x
            runs-on: ubuntu-24.04
            name: runs-on
            steps: [{run: x}]
        """)]
    // No node is skipped. An alias, or a sequence in a sequence, in an anchor that is in another anchor.
    [Arguments("alias in a nested anchor",
        """
        on: push
        jobs:
          d: &j
            runs-on: &r ubuntu-24.04
            env: &e
              A: *r
              B: c
            steps: &s
              - &t
                run: x
              - *t
          e: *j
          f:
            runs-on: *r
            env: *e
            steps: *s
        """,
        """
        on: push
        jobs:
          d:
            runs-on: ubuntu-24.04
            env:
              A: ubuntu-24.04
              B: c
            steps:
              - run: x
              - run: x
          e:
            runs-on: ubuntu-24.04
            env:
              A: ubuntu-24.04
              B: c
            steps:
              - run: x
              - run: x
          f:
            runs-on: ubuntu-24.04
            env:
              A: ubuntu-24.04
              B: c
            steps:
              - run: x
              - run: x
        """)]
    [Arguments("sequence at the start of a nested anchored sequence",
        """
        on: push
        jobs:
          d:
            runs-on: ubuntu-24.04
            strategy: &o {matrix: {os: [a], obj: [&n [[x], [y]]]}}
            steps: [{run: x}]
          e:
            runs-on: ubuntu-24.04
            strategy: *o
            steps: [{run: x}]
          f:
            runs-on: ubuntu-24.04
            strategy: {matrix: {os: [a], obj: [*n ]}}
            steps: [{run: x}]
        """,
        """
        on: push
        jobs:
          d:
            runs-on: ubuntu-24.04
            strategy: {matrix: {os: [a], obj: [[[x], [y]]]}}
            steps: [{run: x}]
          e:
            runs-on: ubuntu-24.04
            strategy: {matrix: {os: [a], obj: [[[x], [y]]]}}
            steps: [{run: x}]
          f:
            runs-on: ubuntu-24.04
            strategy: {matrix: {os: [a], obj: [[[x], [y]]]}}
            steps: [{run: x}]
        """)]
    // An item without a value is not a node for VYaml, and still has the anchor of the node before it.
    [Arguments("item without a value behind an anchor",
        """
        on: push
        jobs:
          d:
            runs-on: &r
              - &a x
              -
              - y
            name: *a
            steps: [{run: *a }]
          e:
            runs-on: *r
            name: *a
            steps: [{run: *a }]
        """,
        """
        on: push
        jobs:
          d:
            runs-on:
              - x
              -
              - y
            name: x
            steps: [{run: x}]
          e:
            runs-on:
              - x
              -
              - y
            name: x
            steps: [{run: x}]
        """)]
    // A quoted number is a string, so the copy in a number field is an error.
    [Arguments("quoted scalar in a field of another type",
        """
        on: push
        env: {T: &t "5"}
        jobs:
          d:
            runs-on: ubuntu-24.04
            timeout-minutes: *t
            steps: [{run: x}]
        """,
        """
        on: push
        env: {T: "5"}
        jobs:
          d:
            runs-on: ubuntu-24.04
            timeout-minutes: "5"
            steps: [{run: x}]
        """)]
    public async Task Parse_AnchorsAndAliases_AreAsIfCopied(string name, string withAnchors, string copied)
    {
        await Assert.That(Describe(withAnchors)).IsEqualTo(Describe(copied)).Because(name);
    }

    [Test]
    [Arguments("*j")]
    [Arguments("[*j]")]
    [Arguments("{a: {b: *j}}")]
    public async Task Parse_RecursiveAliasInSkippedNode_IsReported(string value)
    {
        using var result = Parse($$"""
            on: push
            jobs:
              d: &j
                runs-on: ubuntu-24.04
                foo: {{value}}
                steps: [{run: x}]
            """);

        var messages = result.Diagnostics.Select(x => x.Message).Where(x => !x.Contains("unexpected key", StringComparison.Ordinal));
        await Assert.That(messages).IsEquivalentTo(["recursive alias \"j\" is found. anchor was declared at line:3, column:6"]);
    }

    // A copy of the recursive alias is at the alias. Both keys of the node are read, so nothing else is reported for the copy.
    [Test]
    public async Task Parse_AliasOfNodeWithRecursiveAlias_IsReportedAtTheRecursiveAlias()
    {
        using var result = Parse("""
            on: push
            jobs:
              d: &j
                env: *j
                runs-on: ubuntu-24.04
                steps: [{run: x}]
              e: *j
            """);

        var diagnostics = result.Diagnostics.Select(x => $"{x.Location.StartLine}:{x.Location.StartColumn} {x.Message}");
        await Assert.That(diagnostics).IsEquivalentTo(
        [
            "4:10 jobs.'d'.env must be object",
            "4:10 jobs.'e'.env must be object",
            "4:10 recursive alias \"j\" is found. anchor was declared at line:3, column:6",
        ]);
        await Assert.That(result.Workflow.Jobs.Count).IsEqualTo(2);
    }

    // The comment holds another alias indicator, which is not the alias.
    [Test]
    public async Task Parse_RecursiveAliasWithACommentBehindIt_IsReportedAtTheAlias()
    {
        using var result = Parse("""
            on: push
            jobs:
              d: &j
                env: *j  # *x
                runs-on: ubuntu-24.04
                steps: [{run: x}]
            """);

        var diagnostics = result.Diagnostics.Select(x => $"{x.Location.StartLine}:{x.Location.StartColumn} {x.Message}");
        await Assert.That(diagnostics).IsEquivalentTo(
        [
            "4:10 jobs.'d'.env must be object",
            "4:10 recursive alias \"j\" is found. anchor was declared at line:3, column:6",
        ]);
    }

    // The comment starts right after the comma and holds `*j`.
    [Test]
    public async Task Parse_RecursiveAliasBehindACommentAfterAComma_IsReportedAtTheAlias()
    {
        using var result = Parse("""
            on: push
            jobs:
              d: &j
                env: [1,# *j
                  *j]
                runs-on: ubuntu-24.04
                steps: [{run: x}]
            """);

        var diagnostics = result.Diagnostics.Select(x => $"{x.Location.StartLine}:{x.Location.StartColumn} {x.Message}");
        await Assert.That(diagnostics).Contains("5:7 recursive alias \"j\" is found. anchor was declared at line:3, column:6");
    }

    [Test]
    public async Task Parse_AliasOfNestedNodeWithRecursiveAlias_IsReportedAtTheRecursiveAlias()
    {
        using var result = Parse("""
            on: push
            jobs:
              d: &j
                runs-on: ubuntu-24.04
                steps:
                  - &s
                    env: *s
                    run: x
                  - *s
            """);

        var diagnostics = result.Diagnostics.Select(x => $"{x.Location.StartLine}:{x.Location.StartColumn} {x.Message}");
        await Assert.That(diagnostics).IsEquivalentTo(
        [
            "7:14 jobs.'d'.steps[1] env must be object",
            "7:14 jobs.'d'.steps[2] env must be object",
            "7:14 recursive alias \"s\" is found. anchor was declared at line:6, column:9",
            "3:6 anchor \"j\" is defined but not used",
        ]);
    }

    // The root is not a recorded anchor, so each alias of it is read as an alias of an anchor that is not complete. The
    // first three cases have no other anchor open at the alias. In the last case the alias is inside an anchored node that
    // another job reads again, and it is still reported once.
    [Test]
    [Arguments("alias at the top level",
        """
        --- &root
        on: push
        x: *root
        jobs:
          d:
            runs-on: ubuntu-24.04
            steps: [{run: x}]
        """,
        "3:4 recursive alias \"root\" is found. anchor was declared at line:1, column:5")]
    [Arguments("alias in a step of a root without a document start",
        """
        &root
        on: push
        jobs:
          d:
            runs-on: ubuntu-24.04
            steps:
              - uses: actions/checkout@v6
                with:
                  ref: *root
        """,
        "9:16 recursive alias \"root\" is found. anchor was declared at line:1, column:1")]
    [Arguments("alias in a flow root",
        """
        &root {on: push, jobs: {d: {runs-on: ubuntu-24.04, steps: [{run: x, env: *root}]}}}
        """,
        "1:74 recursive alias \"root\" is found. anchor was declared at line:1, column:1")]
    [Arguments("alias inside another anchored node",
        """
        --- &root
        on: push
        jobs:
          d: &j
            runs-on: ubuntu-24.04
            env: *root
            steps: [{run: x}]
          e: *j
        """,
        "6:10 recursive alias \"root\" is found. anchor was declared at line:1, column:5")]
    public async Task Parse_AliasOfTheRoot_IsReportedAsRecursive(string name, string yaml, string expected)
    {
        using var result = Parse(yaml);

        var recursive = result.Diagnostics
            .Where(x => x.Message.StartsWith("recursive alias", StringComparison.Ordinal))
            .Select(x => $"{x.Location.StartLine}:{x.Location.StartColumn} {x.Message}");
        await Assert.That(recursive).IsEquivalentTo([expected]).Because(name);
    }

    // The parser diagnostics and the parsed values. A copy has the positions of its anchor, so positions are left out.
    private static string Describe(string yaml)
    {
        using var result = Parse(yaml);
        var text = new StringBuilder();
        foreach (var diagnostic in result.Diagnostics)
        {
            text.Append(DefinedAt().Replace(diagnostic.Message, "previously defined at ?")).Append('\n');
        }

        var json = new ArrayBufferWriter<byte>();
        WorkflowFlowJson.Write(json, result.Workflow, "wf.yml");
        text.Append(JsonLine().Replace(Encoding.UTF8.GetString(json.WrittenSpan), "")).Append('\n');

        AppendEnv(text, result.Workflow.Env);
        foreach (var job in result.Workflow.Jobs)
        {
            text.Append(job.Key.Decode()).Append(' ').Append(job.Value.Name.Decode()).Append('\n');
            AppendEnv(text, job.Value.Env);
        }

        return text.ToString();
    }

    private static void AppendEnv(StringBuilder text, EnvRef env)
    {
        foreach (var variable in env.Vars)
        {
            text.Append(variable.Value.Name.Decode()).Append('=').Append(variable.Value.Value.Decode()).Append('\n');
        }
    }

    private static ParseResult Parse(string yaml) => WorkflowParser.Parse(Encoding.UTF8.GetBytes(yaml.ReplaceLineEndings("\n")), "wf.yml");

    [GeneratedRegex("previously defined at line:[0-9]+,col:[0-9]+")]
    private static partial Regex DefinedAt();

    [GeneratedRegex("\"(line|endLine)\":[0-9]+,?")]
    private static partial Regex JsonLine();
}
