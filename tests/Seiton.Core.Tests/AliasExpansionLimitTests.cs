using System.Text;
using Seiton.Core.Linting;
using Seiton.Core.Parsing;
using VYaml.Parser;

namespace Seiton.Core.Tests;

/// <summary>
/// Aliases of aliases grow exponentially, so a small file can need any amount of memory, time, and stack. The parser stops
/// at an alias that expands the document over a limit. A document without aliases has no such limit.
/// </summary>
public sealed class AliasExpansionLimitTests
{
    private const int MaxNodes = 50_000;
    private const int MaxTextBytes = 15 * 1024 * 1024;
    private const string NodeMessage = "yaml parse failure: The alias expansion exceeds the maximum allowed 50000 YAML nodes at Line: ";
    private const string TextMessage = "yaml parse failure: The alias expansion exceeds the maximum allowed 15 MB of text at Line: ";
    private const string DepthMessage = "yaml parse failure: The nesting depth exceeds the maximum allowed depth of 64 at Line: ";
    private const string Jobs = "jobs: {d: {runs-on: ubuntu-24.04, steps: [{run: x}]}}\n";

    // The nodes are the events of the document with a copy for each alias. The four events behind the last alias are not in
    // an alias.
    [Test]
    [Arguments(MaxNodes, false)]
    [Arguments(MaxNodes + 1, true)]
    public async Task Parse_NodesUpToTheLastAlias_AreLimited(int nodes, bool isFatal)
    {
        static string Build(int filler, Func<int, string> alias) =>
            $"on: push\n{Jobs}foo: [{Repeat("x", filler, ",")}]\nbar: &a [{Repeat("x", 98, ",")}]\nbaz: [{alias(100)}]\n";

        static string Copies(int count) => Repeat($"[{Repeat("x", 98, ",")}]", count, ",");

        var filler = nodes + 4 - CountEvents(Build(0, Copies));
        var yaml = Build(filler, count => Repeat("*a", count, ", "));
        await Assert.That(CountEvents(Build(filler, Copies))).IsEqualTo(nodes + 4);

        using var result = Parse(yaml);

        await Assert.That(result.HasFatalError).IsEqualTo(isFatal);
        if (isFatal)
        {
            // The last alias of the last line.
            var line = yaml.Split('\n')[^2];
            var start = yaml.LastIndexOf("*a", StringComparison.Ordinal);
            var fatal = result.Diagnostics[^1];
            await Assert.That(fatal.Message).IsEqualTo($"{NodeMessage}5, Col: {line.Length - 3}, Idx: {start}");
            await Assert.That((fatal.Severity, fatal.Location.StartLine, fatal.Location.StartColumn, fatal.Location.Start))
                .IsEqualTo((DiagnosticSeverity.Error, 5, line.Length - 2, start));
        }
    }

    // The reader's mark is behind the comment that follows the alias over the limit. The comment holds other alias indicators,
    // or is a long line.
    [Test]
    [Arguments("  # *a *b")]
    [Arguments("\n# xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx")]
    public async Task Parse_NodesOverTheLimit_AreReportedAtTheAlias(string behind)
    {
        using var result = Parse($"on: push\n{Jobs}foo: &a [{Repeat("x", 98, ",")}]\nbar: &b [{Repeat("*a", 300, ", ")}]\nbaz: *b{behind}\n");

        await Assert.That(result.Diagnostics[^1].Message).StartsWith(NodeMessage);
        await Assert.That((result.Diagnostics[^1].Location.StartLine, result.Diagnostics[^1].Location.StartColumn)).IsEqualTo((5, 6));
    }

    [Test]
    public async Task Parse_ManyAnchorsAndRecursiveAliases_AreAllReported()
    {
        var unused = string.Join(", ", Enumerable.Range(0, 40).Select(i => $"A{i}: &a{i} x"));
        var recursive = string.Join(", ", Enumerable.Range(0, 40).Select(i => $"A{i}: *j"));

        using var result = Parse($"on: push\nenv: {{{unused}}}\njobs:\n  d: &j\n    runs-on: ubuntu-24.04\n    env: {{{recursive}}}\n    steps: [{{run: x}}]\n");

        await Assert.That(result.Diagnostics.Count(x => x.Message.EndsWith("is defined but not used", StringComparison.Ordinal))).IsEqualTo(40);
        await Assert.That(result.Diagnostics.Count(x => x.Message.StartsWith("recursive alias", StringComparison.Ordinal))).IsEqualTo(40);
    }

    [Test]
    public async Task Parse_ManyNodesOutsideAliases_AreNotLimited()
    {
        var nodes = Repeat("x", 2 * MaxNodes, ",");

        using var withoutAlias = Parse($"on: push\n{Jobs}foo: [{nodes}]\n");
        using var behindAlias = Parse($"on: push\n{Jobs}foo: &a [x]\nbar: *a\nbaz: [{nodes}]\n");

        await Assert.That(withoutAlias.HasFatalError).IsFalse();
        await Assert.That(behindAlias.HasFatalError).IsFalse();
    }

    // The anchored node is not in the sum.
    [Test]
    [Arguments(MaxTextBytes / 16384, false)]
    [Arguments(MaxTextBytes / 16384 + 1, true)]
    public async Task Parse_TextOfAliases_IsLimited(int aliases, bool isFatal)
    {
        using var result = Parse($"on: push\n{Jobs}foo: &a {new string('x', 16384)}\nbar: [{Repeat("*a", aliases, ", ")}]\n");

        await Assert.That(result.HasFatalError).IsEqualTo(isFatal);
        if (isFatal)
        {
            await Assert.That(result.Diagnostics[^1].Message).StartsWith(TextMessage);
            await Assert.That(result.Diagnostics[^1].Location.StartLine).IsEqualTo(4);
        }
    }

    // GitHub counts two bytes for a UTF-16 code unit, and the limit is 10 MB. Three bytes of UTF-8 are one code unit here.
    [Test]
    public async Task Parse_TextOfAliases_IsNotOverTheLimitWhenItIsNotForGitHub()
    {
        var text = new string('あ', 5000);

        using var result = Parse($"on: push\n{Jobs}foo: &a {text}\nbar: [{Repeat("*a", 10 * 1024 * 1024 / 2 / 5000, ", ")}]\n");

        await Assert.That(result.HasFatalError).IsFalse();
    }

    // The levels of an alias count like those of a copy.
    [Test]
    [Arguments(1)]
    [Arguments(40)]
    public async Task Parse_DepthOfAliases_IsLimitedAsForACopy(int anchoredLevels)
    {
        var fatal = 0;
        for (var levels = 58 - anchoredLevels; levels < 68 - anchoredLevels; levels++)
        {
            var node = Nested(anchoredLevels, "x");
            using var aliased = Parse($"on: push\n{Jobs}foo: &a {node}\nbar: {Nested(levels, "*a ")}\n");
            using var copied = Parse($"on: push\n{Jobs}foo: {node}\nbar: {Nested(levels, node)}\n");

            await Assert.That(aliased.HasFatalError).IsEqualTo(copied.HasFatalError);
            if (aliased.HasFatalError)
            {
                fatal++;
                await Assert.That(aliased.Diagnostics[^1].Message).StartsWith(DepthMessage);
                await Assert.That(aliased.Diagnostics[^1].Location.StartLine).IsEqualTo(4);
            }
        }

        await Assert.That(fatal).IsBetween(1, 9);
    }

    // Each anchor adds levels to the one before. Without a limit the parser overflows the stack, which ends the process.
    [Test]
    [Arguments("matrix")]
    [Arguments("unknown key")]
    public async Task Parse_ChainOfAliases_IsLimited(string place)
    {
        var chain = new StringBuilder();
        for (var i = 0; i < 28; i++)
        {
            chain.Append($"        a{i}: &a{i} {Nested(50, i == 0 ? "x" : $"*a{i - 1} ")}\n");
        }

        using var result = Parse(In(place, chain.ToString()));

        await Assert.That(result.HasFatalError).IsTrue();
        await Assert.That(result.Diagnostics[^1].Message).StartsWith(DepthMessage);
    }

    [Test]
    [Arguments("matrix")]
    [Arguments("env")]
    [Arguments("unknown key")]
    [Arguments("anchored job")]
    public async Task Check_AliasesOfAliases_AreLimited(string place)
    {
        var levels = new StringBuilder($"        a0: &a0 [{Repeat("x", 10, ", ")}]\n");
        for (var i = 1; i < 60; i++)
        {
            levels.Append($"        a{i}: &a{i} [{Repeat($"*a{i - 1}", 10, ", ")}]\n");
        }

        var yaml = Encoding.UTF8.GetBytes(In(place, levels.ToString()));
        var before = GC.GetAllocatedBytesForCurrentThread();
        using var result = new LintEngine().Check(yaml, ".github/workflows/a.yml");
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        await Assert.That(result.Diagnostics.Count(x => x.Message.StartsWith(NodeMessage, StringComparison.Ordinal))).IsEqualTo(1);
        await Assert.That(allocated).IsLessThan(32 * 1024 * 1024);
    }

    // 50 anchors are open when the aliases are read.
    [Test]
    public async Task Parse_AliasesInNestedAnchors_AreRecordedOnce()
    {
        var open = string.Concat(Enumerable.Range(0, 50).Select(i => $"&n{i} ["));
        var yaml = Encoding.UTF8.GetBytes($"on: push\n{Jobs}foo: {open}&a [{Repeat("x", 98, ",")}],{Repeat("*a ", 450, ",")}{new string(']', 50)}\n");

        var before = GC.GetAllocatedBytesForCurrentThread();
        using var result = WorkflowParser.Parse(yaml, "wf.yml");
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        await Assert.That(result.HasFatalError).IsFalse();
        await Assert.That(allocated).IsLessThan(4 * 1024 * 1024);
    }

    // An alias is stored as one event and expanded when it is read, also through more than one level.
    [Test]
    public async Task Parse_AliasesInAnchors_AreExpandedInEachCopy()
    {
        using var result = Parse("""
            on: push
            env: &e
              A: &a x
              B: &b y
            jobs:
              d: &d
                runs-on: &r [*a , *b ]
                env: *e
                steps: &s
                  - &step {run: *a , env: *e }
                  - *step
              e:
                runs-on: *r
                env: *e
                steps: *s
              f: *d
            """);

        await Assert.That(result.Diagnostics.Select(x => x.Message)).IsEmpty();
        foreach (var job in result.Workflow.Jobs)
        {
            var values = new List<string>();
            foreach (var label in job.Value.RunsOn.Labels)
            {
                values.Add(label.Decode());
            }

            foreach (var variable in job.Value.Env.Vars)
            {
                values.Add($"{variable.Value.Name.Decode()}={variable.Value.Value.Decode()}");
            }

            await Assert.That(values).IsEquivalentTo(["x", "y", "A=x", "B=y"]);
            await Assert.That(job.Value.Steps.Count).IsEqualTo(2);
        }

        await Assert.That(result.Workflow.Jobs.Count).IsEqualTo(3);
    }

    private static string In(string place, string lines) => place switch
    {
        "matrix" => $"on: push\njobs:\n  d:\n    runs-on: ubuntu-24.04\n    strategy:\n      matrix:\n{lines}    steps: [{{run: x}}]\n",
        "env" => $"on: push\nenv:\n{lines}{Jobs}",
        "unknown key" => $"on: push\nfoo:\n{lines}{Jobs}",
        "anchored job" => $"on: push\njobs:\n  d: &d\n    runs-on: ubuntu-24.04\n    foo:\n{lines}    steps: [{{run: x}}]\n  e: *d\n",
        _ => throw new ArgumentOutOfRangeException(nameof(place)),
    };

    private static string Repeat(string text, int count, string separator) => string.Join(separator, Enumerable.Repeat(text, count));

    private static string Nested(int levels, string text) => new string('[', levels) + text + new string(']', levels);

    private static int CountEvents(string yaml)
    {
        var parser = YamlParser.FromBytes(Encoding.UTF8.GetBytes(yaml));
        var count = 0;
        while (parser.Read())
        {
            count++;
        }

        return count;
    }

    private static ParseResult Parse(string yaml) => WorkflowParser.Parse(Encoding.UTF8.GetBytes(yaml.ReplaceLineEndings("\n")), "wf.yml");
}
