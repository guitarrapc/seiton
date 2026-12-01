using System.Text;
using Seiton.Core.Linting;
using Seiton.Core.Linting.Rules;
using Seiton.Core.Parsing;

namespace Seiton.Core.Tests;

// The YAML parser gives the decoded value of a scalar and not its position (parser spec §2.6). These tests are about the
// scalars whose source text is not the value: the lines of a scalar are joined, and the indentation is removed.
public sealed class ScalarLocationTests
{
    // « and » mark the text that the slice of one scalar has to cover. They are removed before the text is read.
    [Test]
    // Plain
    [Arguments("a: «x»\nb: z\n")]
    [Arguments("a: «x\n  y»\nb: z\n")]
    [Arguments("- a: «x\n    y»\n  b: z\n")]
    [Arguments("a:\n  «x\n  y»\nb: z\n")]
    [Arguments("a:\n  «x\n      y\n   w»\nb: z\n")]
    [Arguments("a: «x\n\n  y»\nb: z\n")]
    [Arguments("a: «x\n\n\n  y\n   \n  w»\nb: z\n")]
    [Arguments("a: «x  \t\n  y» \nb: z\n")]
    [Arguments("a: «x\r\n  y»\r\nb: z\r\n")]
    [Arguments("a: «x\r\n\r\n\r\n  y»\r\nb: z\r\n")]
    [Arguments("a: «x\r  y»\nb: z\n")]
    [Arguments("a: # x\r  «x\n  y»\n")]
    [Arguments("a: «x\n  y»")]
    [Arguments("a: «x\n  y»\n...\n")]
    [Arguments("---\na: «x\n  y»\n---\nb: z\n")]
    [Arguments("%YAML 1.2\n---\na: «x\n  y»\n")]
    [Arguments("\uFEFFa: «x\n  y»\n")]
    [Arguments("a: # x y\n  «x\n  y» # x y\n# x y\nb: z\n")]
    [Arguments("a: &x «x\n  y»\nb: *x\n")]
    [Arguments("a: !!str «x\n  y»\nb: z\n")]
    [Arguments("a: &q !!str\n  «x\n  y»\nb: z\n")]
    [Arguments("{a: «x\n  y», b: z}\n")]
    [Arguments("{\"a\":«x\n  y», b: z}\n")]
    [Arguments("[«x\n  y», z]\n")]
    [Arguments("{a: «x\n  y» # c\n  , b: z}\n")]
    [Arguments("- - «x\n    y»\n  - z\n")]
    [Arguments("? x\n: «w\n  v»\n")]
    [Arguments("a: «-x\n  - y\n  ?z :w»\nb: z\n")]
    [Arguments("a: «x#y\n  y#z»\nb: z\n")]
    [Arguments("a: «x 'q'\n  \"y\" 'z''»\nb: z\n")]
    [Arguments("a: «x \\\n  y»\nb: z\n")]
    [Arguments("a: «x   w\n  y   v»\nb: z\n")]
    [Arguments("x: «x x\n  x»\nb: z\n")]
    [Arguments("a: «あ\n  い»\nb: z\n")]
    [Arguments("a: null\nb: «x\n  y»\nc: ~\nd: z\n")]
    [Arguments("a: ''\nb: «x\n  y»\n")]
    [Arguments("null: «x\n  y»\n")]
    [Arguments("a: |\n\n\nb: «x\n  y»\n")]
    [Arguments("a: >-\nb: «x\n  y»\n")]
    [Arguments("a: *x\nb: «x\n  y»\n", true)]
    // Plain, behind what is not a scalar or does not move the search position
    [Arguments("\uFEFF- «x\n  y»\n")]
    [Arguments("%YAML 1.2\n--- \n- «x\n  y»\n")]
    [Arguments("---\n- «x\n  y»\n")]
    [Arguments("- z\n...\n---\n- «x\n  y»\n")]
    [Arguments("- &x v\n- *x\n- «x\n  y»\n")]
    [Arguments("- ''\n- \"\"\n- «x\n  y»\n")]
    [Arguments("- null\n- ~\n- Null\n- NULL\n-\n- «x\n  y»\n")]
    [Arguments("- |\n- >-\n- «x\n  y»\n")]
    [Arguments("a: null\n«n»: z\n")]
    [Arguments("- null\n- «null\n  - nul»\n")]
    // Plain, and the same text elsewhere
    [Arguments("a: «x\n  y»\nb: x y\n")]
    [Arguments("b: x y\na: «x\n  y»\nc: z\n")]
    [Arguments("a: «x\n  y»\nb: x\n  y\n")]
    [Arguments("b: x\n  y\na: «x\n  y»\n")]
    [Arguments("a: «x\n  y»\nx y: z\n")]
    // Quoted
    [Arguments("a: \"«x\n  y»\"\nb: x y\n")]
    [Arguments("b: x y\na: \"«x\n  y»\"\nc: z\n")]
    [Arguments("a: '«x\n  y»'\nb: x y\n")]
    [Arguments("a: '«x\n  y»'\nb: 'x y'\n")]
    [Arguments("a: '«x\n\n  y»'\nb: |-\n  x\n  y\n")]
    [Arguments("a: '«x\r\n\r\n  y»'\r\nb: z\r\n")]
    [Arguments("a: \"«x\r\n\r\n\r\n  y»\"\r\nb: z\r\n")]
    [Arguments("a: \"«x\\\r\n\r\n  y»\"\r\nb: z\r\n")]
    [Arguments("a: '«x\r  y»'\nb: z\n")]
    [Arguments("a: '«x''\n  y»'\nb: z\n")]
    [Arguments("a: \"«x\n\n  \\ny»\"\nb: z\n")]
    [Arguments("{\"a\":\"«x\n y»\", b: z}\n")]
    // Literal
    [Arguments("a: |\n  «x\n  y\n»b: z\n")]
    [Arguments("a: |-\n  «x\n  y»\nb: z\n")]
    [Arguments("a: |+\n  «x\n\n\n»b: z\n")]
    [Arguments("a: |\n  «x\n\n    y\n»\nb: z\n")]
    [Arguments("a: |\n«\n  x\n  y\n»b: z\n")]
    [Arguments("a: |-\n«\n  x»\nb: z\n")]
    [Arguments("a: |- # c\n«\n  x»\nb: z\n")]
    [Arguments("a: |-\n«\n\n  x»\nb: z\n")]
    [Arguments("a: |-\n  «\n  x»\nb: z\n")]
    [Arguments("a: |-\r\n«\r\n  x»\r\nb: z\r\n")]
    [Arguments("a: |2\n  «  x\n  y\n»b: z\n")]
    [Arguments("a: |2\n  «\n    x\n  y\n»b: z\n")]
    [Arguments("a: |\n  «x\n \n  y\n»b: z\n")]
    [Arguments("a: |\n  «x\n     \n  y\n»b: z\n")]
    [Arguments("a: |\r\n  «x\r\n  y\r\n»b: z\r\n")]
    [Arguments("a: |\n  «x\n  y»")]
    [Arguments("a: |+\n  «x\n  y»")]
    [Arguments("a: |-\n  «x»\n\n\n")]
    [Arguments("a: | # x\n  «# x\n  x\n»b: z\n")]
    [Arguments("a: |\n  «x ''\n  \"y\"\n»b: z\n")]
    [Arguments("a: |-\n  «x\n  y»\nb: |-\n  x\n  y\n")]
    [Arguments("b: |-\n  x\n  y\na: |-\n  «x\n  y»\n")]
    [Arguments("a: |\n  x\n\"b\": «x\n  y»\n")]
    // Folded
    [Arguments("a: >\n  «x\n  y\n»b: z\n")]
    [Arguments("a: >-\n  «x\n  y»\nb: x y\n")]
    [Arguments("b: x y\na: >-\n  «x\n  y»\nc: z\n")]
    [Arguments("a: >- # x y\n  «x\n  y»\nb: z\n")]
    [Arguments("a: >\n  «x\n\n  y\n»b: z\n")]
    [Arguments("a: >-\n  «x\n\n\n  y»\nb: z\n")]
    [Arguments("a: >-\n  «x\n    y\n  z»\nb: z\n")]
    [Arguments("a: >-\n  «x\n\n    y\n\n  z»\nb: z\n")]
    [Arguments("a: >-\n«\n  x\n  y»\nb: z\n")]
    [Arguments("a: >-\n  «x  \n  y»\nb: z\n")]
    [Arguments("a: >-\n  «x\n     \n  y»\nb: z\n")]
    [Arguments("a: >\r\n  «x\r\n\r\n\r\n  y\r\n    z\r\n  w\r\n»\r\nb: z\r\n")]
    [Arguments("a: >+\n  «x\n  y\n\n»b: z\n")]
    [Arguments("- >-\n  «x\n  y»\n- z\n")]
    public async Task GetScalarSlice_CoversScalarInSource(string marked, bool needsAnchor = false)
    {
        var text = (needsAnchor ? "q: &x v\n" : "") + marked;
        var begin = text.IndexOf('«');
        var end = text.IndexOf('»') - 1;
        text = text.Replace("«", "", StringComparison.Ordinal).Replace("»", "", StringComparison.Ordinal);
        var source = Encoding.UTF8.GetBytes(text);
        var start = Encoding.UTF8.GetByteCount(text.AsSpan(0, begin));
        var expected = new Utf8Slice(start, Encoding.UTF8.GetByteCount(text.AsSpan(begin, end - begin)));

        await Assert.That(ReadScalarSlices(source)).Contains(expected);
    }

    // A tab at the start of a line is in the value of the YAML parser, so the text does not decode to the value.
    [Test]
    [Arguments("a:\n  «\tx»\nb: z\n")]
    [Arguments("- «\tx»\n- z\n")]
    [Arguments("a:\n  \tx\n  y\n«b»: z\n")]
    [Arguments("a:\n  \tx\n  y\nb: «x\n  y»\n")]
    [Arguments("a:\n  \tx\n  y\nb: '«z»'\n")]
    public async Task GetScalarSlice_ValueOfAnotherSpelling_IsSearchedAndDoesNotMoveTheScalarsAfterIt(string marked)
    {
        await GetScalarSlice_CoversScalarInSource(marked);
    }

    // Every scalar on its own, so that a wrong slice also shows on the scalars after it.
    [Test]
    public async Task GetScalarSlice_ScalarsOnSeveralLines_AreLocatedInOrder()
    {
        var text = "a: one\n  two\nb: one two\nc: >-\n  one\n  two\nd: 'one\n  two'\ne: |-\n\n  one\n  two\nf: one two\n";
        var source = Encoding.UTF8.GetBytes(text);

        var slices = ReadScalarSlices(source).Select(x => Encoding.UTF8.GetString(x.AsSpan(source))).ToArray();

        await Assert.That(slices).IsEquivalentTo((string[])["a", "one\n  two", "b", "one two", "c", "one\n  two", "d", "one\n  two", "e", "\n  one\n  two", "f", "one two"]);
        await Assert.That(ReadScalarSlices(source).Select(x => x.Offset)).IsInOrder();
    }

    private static List<Utf8Slice> ReadScalarSlices(byte[] source)
    {
        var slices = new List<Utf8Slice>();
        var reader = new VYamlStreamAdapter(source);
        try
        {
            while (reader.Read())
            {
                if (reader.CurrentKind == YamlEventKind.Scalar)
                {
                    slices.Add(reader.GetScalarSlice());
                }
            }
        }
        finally
        {
            reader.Dispose();
        }

        return slices;
    }

    [Test]
    [Arguments("a: «x\n  y»\nb: x y\n", false)]
    [Arguments("a: \"«x\n  y»\"\nb: x y\n", true)]
    [Arguments("b: \"x y\"\na: «x\n  y»\n", false)]
    [Arguments("b: x y\na: '«x\n  y»'\n", true)]
    [Arguments("a: |-\n«\n  x»\nb: 'z'\n", false)]
    [Arguments("a: >-\n  «x\n  y»\nb: 'x y'\n", false)]
    public async Task Reader_ScalarOnSeveralLines_QuotingAndStartAreThoseOfTheScalar(string marked, bool isQuoted)
    {
        var start = marked.IndexOf('«');
        var source = Encoding.UTF8.GetBytes(marked.Replace("«", "", StringComparison.Ordinal).Replace("»", "", StringComparison.Ordinal));
        var found = new List<(bool Quoted, int Offset, int Line, int Column)>();
        var reader = new VYamlStreamAdapter(source);
        try
        {
            while (reader.Read())
            {
                if (reader.CurrentKind == YamlEventKind.Scalar)
                {
                    var mark = reader.CurrentStart;
                    var quoted = reader.IsScalarQuoted();
                    var markAfter = reader.CurrentStart;
                    var slice = reader.GetScalarSlice();
                    if (slice.Offset == start)
                    {
                        found.Add((quoted, mark.Position, mark.Line, mark.Col));
                        found.Add((reader.IsScalarQuoted(), reader.CurrentStart.Position, reader.CurrentStart.Line, reader.CurrentStart.Col));
                        found.Add((quoted, markAfter.Position, markAfter.Line, markAfter.Col));
                    }
                }
            }
        }
        finally
        {
            reader.Dispose();
        }

        // The start of a quoted scalar is its opening quote.
        var offset = isQuoted ? start - 1 : start;
        var line = source.AsSpan(0, offset).Count((byte)'\n') + 1;
        var column = offset - source.AsSpan(0, offset).LastIndexOf((byte)'\n');
        await Assert.That(found.Count).IsEqualTo(3);
        await Assert.That(found.Distinct()).IsEquivalentTo([(isQuoted, offset, line, column)]);
    }

    private const string StepHead = "on: push\njobs:\n  j:\n    runs-on: ubuntu-24.04\n    steps:\n";

    [Test]
    [Arguments("      - if: github.event_name == 'push' &&\n          github.actor == 'x'\n        run: echo a\n      - name: x\n        run: echo b\n")]
    [Arguments("      - if: >\n          github.event_name == 'push' &&\n\n          github.actor == 'x'\n        run: echo a\n      - name: x\n        run: echo b\n")]
    [Arguments("      - if: |\n\n          github.event_name == 'push' &&\n          github.actor == 'x'\n        run: echo a\n      - name: x\n        run: echo b\n")]
    [Arguments("      - if: github.event_name == 'push' &&\r\n          github.actor == 'x'\r\n        run: echo a\r\n")]
    public async Task IfCondRule_ValidConditionOnSeveralLines_NoDiagnostics(string steps)
    {
        using var result = new LintEngine([new IfCondRule()]).Check(Encoding.UTF8.GetBytes(StepHead + steps), "workflow.yml");

        await Assert.That(result.CopyDiagnostics()).IsEmpty();
    }

    [Test]
    [Arguments("      - if: github.event_name ==\n          'push' &&&\n        run: echo a\n", 6)]
    public async Task IfCondRule_InvalidConditionOnSeveralLines_IsReportedAtTheCondition(string steps, int line)
    {
        using var result = new LintEngine([new IfCondRule()]).Check(Encoding.UTF8.GetBytes(StepHead + steps), "workflow.yml");

        var diagnostics = result.CopyDiagnostics();
        await Assert.That(diagnostics.Length).IsGreaterThanOrEqualTo(1);
        await Assert.That(diagnostics.All(x => x.Location.StartLine >= line && x.Location.StartLine <= line + 1)).IsTrue();
    }

    [Test]
    [Arguments("      - if: github.event_name == 'push' &&\n          github.actor == 'x'\n        run: echo a\n")]
    [Arguments("      - if: >-\n\n          github.event_name == 'push' &&\n          github.actor == 'x'\n        run: echo a\n")]
    public async Task IfExprWrapperRule_ConditionOnSeveralLines_ShowsTheConditionAndOffersNoFix(string steps)
    {
        using var result = new LintEngine([new IfExprWrapperRule()]).Check(
            Encoding.UTF8.GetBytes(StepHead + steps), "workflow.yml", new LintConfig { Fix = new FixConfig { Enabled = true } });

        var diagnostic = result.CopyDiagnostics().Single();
        await Assert.That(diagnostic.Message).Contains("github.event_name == 'push' &&");
        await Assert.That(diagnostic.Message).Contains("github.actor == 'x'");
        await Assert.That(diagnostic.Message).DoesNotContain("echo");
        await Assert.That(diagnostic.Fix is null).IsTrue();
    }

    [Test]
    [Arguments("      - run: echo ${{ github.event.issue.title }}\n", 6)]
    [Arguments("      - run: echo\n          ${{ github.event.issue.title }}\n", 7)]
    [Arguments("      - run: |\n\n          echo ${{ github.event.issue.title }}\n", 8)]
    [Arguments("      - run: |- # note\n\n          echo ${{ github.event.issue.title }}\n        id: y\n", 8)]
    [Arguments("      - run: >\n          echo a\n\n          echo ${{ github.event.issue.title }}\n", 9)]
    [Arguments("      - run: echo\r\n          ${{ github.event.issue.title }}\r\n", 7)]
    public async Task TemplateInjectionRule_ScriptOnSeveralLines_IsReportedAtTheExpression(string steps, int line)
    {
        var yaml = "on: issues\n" + StepHead["on: push\n".Length..] + steps;
        using var result = new LintEngine([new TemplateInjectionRule()]).Check(Encoding.UTF8.GetBytes(yaml), "workflow.yml");

        var diagnostic = result.CopyDiagnostics().Single();
        await Assert.That(diagnostic.Location.StartLine).IsEqualTo(line);
        await Assert.That(yaml[diagnostic.Location.Start..]).StartsWith("github.event.issue.title }}");
    }

    [Test]
    [Arguments("      - uses: a/b/p\n          q@0123456789abcdef0123456789abcdef01234567\n        id: z\n")]
    [Arguments("      - uses: |- # c\n\n          a/b@0123456789abcdef0123456789abcdef01234567\n        id: z\n")]
    public async Task UnpinnedUsesRule_PinnedReferenceOnSeveralLines_NoDiagnostics(string steps)
    {
        using var result = new LintEngine([new UnpinnedUsesRule()]).Check(Encoding.UTF8.GetBytes(StepHead + steps), "workflow.yml");

        await Assert.That(result.CopyDiagnostics()).IsEmpty();
    }
}
