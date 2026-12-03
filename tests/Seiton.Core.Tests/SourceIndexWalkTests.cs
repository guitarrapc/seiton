using System.Text;
using Seiton.Core.Parsing;

namespace Seiton.Core.Tests;

/// <summary>
/// The index of a byte of a quoted value in its source text continues from the last index that was mapped. The result must
/// be that of a walk from the opening quote, in any order of indexes and of values.
/// </summary>
public sealed class SourceIndexWalkTests
{
    private static readonly string[] Parts =
    [
        "a", "xyz", " ", "  ", "${{ github.sha }}", "\\\"", "\\n", "\\t", "\\\\", "\\u3042", "\\x41", "\\U0001F600", "\\/", "あ",
        "\n          ", "\n\n          ", "\\\n          ", "\\\n\n          ", "''", "\t",
    ];

    [Test]
    [Arguments('"', 1)]
    [Arguments('"', 2)]
    [Arguments('\'', 3)]
    [Arguments('\'', 4)]
    public async Task SourceIndexOf_AnyOrder_IsTheIndexOfAWalkFromTheQuote(char quote, int seed)
    {
        var random = new Random(seed);
        var checkedValues = 0;
        for (var n = 0; n < 600; n++)
        {
            var texts = new[] { Text(random, quote), Text(random, quote) };
            var yaml = $"on: push\njobs:\n  build:\n    runs-on: ubuntu-24.04\n    steps:\n      - run: {quote}{texts[0]}{quote}\n        name: {quote}{texts[1]}{quote}\n";
            var source = Encoding.UTF8.GetBytes(yaml);
            using var result = WorkflowParser.Parse(source, "wf.yml");
            if (result.HasFatalError || !result.Workflow.Jobs.TryGetValue("build"u8, out var job))
            {
                continue;
            }

            var values = new[] { job.Steps[0].Exec.AsRun().Run, job.Steps[0].Name };
            if (!values[0].HasEscapes || !values[1].HasEscapes)
            {
                continue;
            }

            checkedValues++;
            var expected = values.Select(v => Expected(source, v)).ToArray();
            var queries = new List<(int Value, int Index)>();
            for (var v = 0; v < 2; v++)
            {
                var length = values[v].UnescapedValue.Length;
                queries.AddRange(Enumerable.Range(0, length + 1).Select(i => (v, i)));
                queries.AddRange(Enumerable.Range(0, length + 1).Reverse().Select(i => (v, i)));
                queries.AddRange(Enumerable.Range(0, 3 * length).Select(_ => (v, random.Next(length + 1))));
            }

            // In order, backwards, at random, and alternating between the two values.
            queries.AddRange(Enumerable.Range(0, 200).Select(_ => (random.Next(2), 0)).Select(x => (x.Item1, random.Next(values[x.Item1].UnescapedValue.Length + 1))));
            foreach (var (v, index) in queries)
            {
                var actual = values[v].SourceIndexOf(index);
                if (actual != expected[v][index])
                {
                    await Assert.That((n, v, index, actual)).IsEqualTo((n, v, index, expected[v][index]));
                }
            }
        }

        await Assert.That(checkedValues).IsGreaterThan(100);
    }

    private static int[] Expected(byte[] source, Seiton.Core.Parsing.Ast.StringRef value)
    {
        var unescaped = value.UnescapedValue.ToArray();
        var quote = value.Slice.Offset - 1;
        return Enumerable.Range(0, unescaped.Length + 1)
            .Select(i => QuotedScalarText.TryMatch(source, quote, unescaped, i, out _, out var offset) ? offset - value.Slice.Offset : -1)
            .ToArray();
    }

    private static string Text(Random random, char quote)
    {
        var text = new StringBuilder("e");
        for (var i = random.Next(1, 30); i > 0; i--)
        {
            var part = Parts[random.Next(Parts.Length)];
            if (quote == '\'' && part.StartsWith('\\'))
            {
                continue;
            }

            if (quote == '"' && part == "''")
            {
                continue;
            }

            text.Append(part);
        }

        return text.Append('e').ToString();
    }
}
