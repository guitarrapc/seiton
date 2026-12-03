using System.Text;
using Seiton.Core.Parsing;

namespace Seiton.Core.Tests;

// The cursor continues from the offset before, so the result must not depend on what was asked before.
public sealed class TextPositionCursorTests
{
    public static IEnumerable<Func<string>> Documents()
    {
        yield return () => "";
        yield return () => "\n";
        yield return () => "\n\n\n";
        yield return () => "a";
        yield return () => "a\n";
        yield return () => "a\nb";
        yield return () => "a\r\nbc\r\n\r\nd";
        yield return () => "a\rb\nc\r";
        yield return () => "あ: い\nう: 😀え\n";
        yield return () => new string('x', 90) + "\n" + new string('y', 40);
        yield return () => "a: 1\nb:\n  - c\n\n  - " + new string('d', 70) + "\n\n\nwith: {}\n";
        yield return () => string.Concat(Enumerable.Repeat("ab\n", 60));
    }

    // What the cursor keeps is decided by the last offset alone. Every pair of offsets is therefore every way to reach one.
    [Test]
    [MethodDataSource(nameof(Documents))]
    public async Task Locate_AfterAnyOtherOffset_EqualsCountFromStart(string document)
    {
        var source = Encoding.UTF8.GetBytes(document);
        var wrong = new List<string>();
        for (var before = 0; before <= source.Length + 2; before++)
        {
            for (var offset = 0; offset <= source.Length + 2; offset++)
            {
                var cursor = new TextPositionCursor();
                _ = cursor.Locate(source, before);
                var actual = cursor.Locate(source, offset);
                if (actual != CountFromStart(source, offset))
                {
                    wrong.Add($"{before} -> {offset}: {actual}");
                }
            }
        }

        await Assert.That(wrong).IsEmpty();
    }

    [Test]
    [MethodDataSource(nameof(Documents))]
    public async Task Locate_FromAnyKnownPosition_EqualsCountFromStart(string document)
    {
        var source = Encoding.UTF8.GetBytes(document);
        var wrong = new List<string>();
        for (var known = 0; known <= source.Length + 2; known++)
        {
            for (var offset = 0; offset <= source.Length + 2; offset++)
            {
                var cursor = new TextPositionCursor(source, CountFromStart(source, known));
                var actual = cursor.Locate(source, offset);
                if (actual != CountFromStart(source, offset))
                {
                    wrong.Add($"{known} -> {offset}: {actual}");
                }
            }
        }

        await Assert.That(wrong).IsEmpty();
    }

    [Test]
    public async Task Locate_OffsetsInRandomOrder_EqualsCountFromStart()
    {
        var random = new Random(20261201);
        var source = new byte[6000];
        for (var i = 0; i < source.Length; i++)
        {
            // Long lines in the first half and short lines in the second half.
            source[i] = random.Next(i < 3000 ? 400 : 12) == 0 ? (byte)'\n' : (byte)'x';
        }

        var wrong = new List<string>();
        var cursor = new TextPositionCursor();
        for (var i = 0; i < 20_000; i++)
        {
            var offset = random.Next(source.Length + 2);
            var actual = cursor.Locate(source, offset);
            if (actual != CountFromStart(source, offset))
            {
                wrong.Add($"{i} {offset}: {actual}");
            }
        }

        await Assert.That(wrong).IsEmpty();
    }

    // The alias replays the events of the anchor, so the reader goes back to the anchor and forward again.
    [Test]
    [Arguments("a: &x\n  b: c\n  d: 'e'\nf: *x\ng: h\ni: *x\n")]
    [Arguments("a:\nb: ''\nc: null\nd:\n  - \n  - x\ne: \"\"\n")]
    [Arguments("a: |\n  x\n  y\nb: >\n\n  z\nc: p\n  q\n")]
    [Arguments("a: あ\r\nb: 😀\r\nc: d\r\n")]
    public async Task CurrentStart_OtherPositionsAskedBefore_IsTheSame(string document)
    {
        var source = Encoding.UTF8.GetBytes(document);
        var expected = ReadScalarStarts(source, ask: null);
        foreach (var ask in (int[])[0, source.Length / 2, source.Length, source.Length + 5])
        {
            await Assert.That(ReadScalarStarts(source, ask).SequenceEqual(expected)).IsTrue();
        }

        foreach (var start in expected)
        {
            await Assert.That(start).IsEqualTo(CountFromStart(source, start.Offset));
        }
    }

    // The value of a job secret is validated after the reader has left it.
    [Test]
    public async Task Parse_ExpressionErrorInJobSecret_IsAtTheValue()
    {
        var source = Encoding.UTF8.GetBytes("""
            on: push
            jobs:
              call:
                uses: ./.github/workflows/reusable.yml
                secrets:
                  a: ${{ secrets.A }}
                  b: x ${{ github. }}
                  c: "${{ 1 + }}"
            """.ReplaceLineEndings("\n"));

        using var result = WorkflowParser.Parse(source, "wf.yml");
        var locations = new List<(int Line, int Column)>();
        foreach (var diagnostic in result.Diagnostics)
        {
            locations.Add((diagnostic.Location.StartLine, diagnostic.Location.StartColumn));
        }

        await Assert.That(locations).IsEquivalentTo([(7, 23), (8, 17)]);
    }

    private static List<TextPosition> ReadScalarStarts(byte[] source, int? ask)
    {
        var starts = new List<TextPosition>();
        var reader = new VYamlStreamAdapter(source);
        try
        {
            while (reader.Read())
            {
                if (ask is { } offset)
                {
                    _ = reader.ComputePositionFromOffset(offset);
                }

                if (reader.CurrentKind == YamlEventKind.Scalar)
                {
                    starts.Add(reader.CurrentStart);
                }
            }
        }
        finally
        {
            reader.Dispose();
        }

        return starts;
    }

    private static TextPosition CountFromStart(byte[] source, int offset)
    {
        var end = Math.Min(offset, source.Length);
        var line = 1;
        var lineStart = 0;
        for (var i = 0; i < end; i++)
        {
            if (source[i] == (byte)'\n')
            {
                line++;
                lineStart = i + 1;
            }
        }

        return new TextPosition(offset, line, end - lineStart + 1);
    }
}
