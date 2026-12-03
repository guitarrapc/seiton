using System.Text;
using Seiton.Core.Linting;
using Seiton.Core.Linting.Fixing;

namespace Seiton.Core.Tests;

/// <summary>Compares the line lookups with a count from the start of the document.</summary>
public sealed class Utf8YamlLineHelpersTests
{
    private static readonly string[] Documents =
    [
        "",
        "a",
        "\n",
        "\r\n",
        "\n\n\n",
        "a\n",
        "a\nb",
        "a\nb\n",
        "a\r\nb\r\n\r\n",
        "\n  a: b\n",
        "a:\n  b: c\n\n  # d\n\t e: f\n  with: g\n  with:\n",
        "jobs:\r\n  build:\r\n    runs-on: x\r\n    steps:\r\n      - uses: y\r\n        with: {z: 1}\r\n",
        "a: あ\nい: |\n  う\n\n  え\n",
        "a:\n   \n  b:\n    c: d\n  \t\n",
        "x\n  y:\n\tz:\n  \tw: 1\n \n",
    ];

    [Test]
    public async Task FindLineStartAndEndOffset_EveryLine_IsTheSameAsACount()
    {
        var mismatches = new List<string>();
        foreach (var (utf8, lineStarts, text) in Cases())
        {
            var lines = LineTable(utf8);
            for (var line = -1; line <= lines.Count + 2; line++)
            {
                var expectedStart = line <= 1 ? 0 : line <= lines.Count ? lines[line - 1].Start : utf8.Length;
                var newLine = Array.IndexOf(utf8, (byte)'\n', expectedStart);
                var expectedEnd = newLine < 0 ? utf8.Length : newLine + 1;

                var start = Utf8YamlLineHelpers.FindLineStartOffset(utf8, lineStarts, line);
                var end = Utf8YamlLineHelpers.FindLineEndOffsetIncludingNewLine(utf8, lineStarts, line);
                if (start != expectedStart || end != expectedEnd)
                {
                    mismatches.Add($"{text} line {line}: {start}..{end}, expected {expectedStart}..{expectedEnd}");
                }
            }
        }

        await Assert.That(mismatches).IsEmpty();
    }

    [Test]
    public async Task FindLineNumberFromOffset_EveryOffset_IsTheSameAsACount()
    {
        var mismatches = new List<string>();
        foreach (var (utf8, lineStarts, text) in Cases())
        {
            for (var offset = -1; offset <= utf8.Length + 2; offset++)
            {
                var expected = 1;
                for (var i = 0; i < Math.Min(offset, utf8.Length); i++)
                {
                    expected += utf8[i] == (byte)'\n' ? 1 : 0;
                }

                var line = Utf8YamlLineHelpers.FindLineNumberFromOffset(utf8, lineStarts, offset);
                if (line != expected)
                {
                    mismatches.Add($"{text} offset {offset}: {line}, expected {expected}");
                }
            }
        }

        await Assert.That(mismatches).IsEmpty();
    }

    [Test]
    [Arguments("", "with:")]
    [Arguments("  ", "with:")]
    [Arguments("        ", "with:")]
    [Arguments("", "")]
    [Arguments("    ", "runs-on:")]
    public async Task FindLineWithKey_EveryLineRange_IsTheSameAsACount(string indent, string key)
    {
        var keyUtf8 = Encoding.UTF8.GetBytes(key);
        var mismatches = new List<string>();
        foreach (var (utf8, lineStarts, text) in Cases())
        {
            var lines = LineTable(utf8);
            for (var first = -1; first <= lines.Count + 2; first++)
            {
                for (var last = -1; last <= lines.Count + 3; last++)
                {
                    // A document that ends in a line break has an empty last line, which is not searched.
                    var expected = -1;
                    for (var line = Math.Max(1, first); line <= Math.Min(last, lines.Count) && expected < 0; line++)
                    {
                        var (start, end) = lines[line - 1];
                        if (start < utf8.Length && Utf8YamlLineHelpers.ByteLineHasKeyAtIndent(utf8, start, end, indent, keyUtf8))
                        {
                            expected = line;
                        }
                    }

                    var found = Utf8YamlLineHelpers.FindLineWithKey(utf8, lineStarts, first, last, indent, keyUtf8);
                    if (found != expected)
                    {
                        mismatches.Add($"{text} lines {first}..{last}: {found}, expected {expected}");
                    }
                }
            }
        }

        await Assert.That(mismatches).IsEmpty();
    }

    [Test]
    public async Task GetLineIndentation_EveryLine_IsTheSameAsACount()
    {
        var mismatches = new List<string>();
        foreach (var (utf8, lineStarts, text) in Cases())
        {
            var lines = LineTable(utf8);
            for (var line = 1; line <= lines.Count + 2; line++)
            {
                var expected = line <= lines.Count ? Indentation(utf8, lines[line - 1]) : "";
                var indentation = FixFormatting.GetLineIndentation(utf8, lineStarts, line);
                if (indentation != expected)
                {
                    mismatches.Add($"{text} line {line}: '{indentation}', expected '{expected}'");
                }
            }
        }

        await Assert.That(mismatches).IsEmpty();
    }

    // Line 1 does not read the line starts, so only an argument check reports the missing array there.
    [Test]
    public async Task LineMethods_NullLineStarts_Throw()
    {
        var utf8 = "a:\n  b: c\n"u8.ToArray();

        await Assert.That(() => FixFormatting.GetLineIndentation(utf8, null!, 1)).Throws<ArgumentNullException>();
        await Assert.That(() => FixFormatting.TryInferIndentation(utf8, null!, "  ", null, 1, 1, 2, out _)).Throws<ArgumentNullException>();
    }

    [Test]
    public async Task TryInferIndentation_EveryScope_IsTheSameAsForTheText()
    {
        var mismatches = new List<string>();
        foreach (var (utf8, lineStarts, text) in Cases())
        {
            var source = Encoding.UTF8.GetString(utf8);
            var lineCount = LineTable(utf8).Count;
            for (var parent = 1; parent <= lineCount + 1; parent++)
            {
                for (var first = 1; first <= lineCount + 1; first++)
                {
                    for (var last = first; last <= lineCount + 2; last++)
                    {
                        for (var sibling = 0; sibling <= lineCount + 1; sibling++)
                        {
                            int? siblingLine = sibling == 0 ? null : sibling;
                            var expectedResult = FixFormatting.TryInferIndentation(source, siblingLine, parent, first, last, out var expected);
                            var result = FixFormatting.TryInferIndentation(utf8, lineStarts, FixFormatting.InferIndentationUnit(utf8), siblingLine, parent, first, last, out var indentation);
                            if (result != expectedResult || indentation != expected)
                            {
                                mismatches.Add($"{text} sibling {sibling}, parent {parent}, lines {first}..{last}: {result} '{indentation}', expected {expectedResult} '{expected}'");
                            }
                        }
                    }
                }
            }
        }

        await Assert.That(mismatches).IsEmpty();
    }

    [Test]
    public async Task LintConfig_LineEndingAndIndentationUnit_AreOfTheCurrentDocument()
    {
        var config = new LintConfig();
        foreach (var (utf8, _, text) in Cases())
        {
            // The second run has the same content, so it uses what the first run found.
            for (var run = 0; run < 2; run++)
            {
                config.PrepareForRun([.. utf8], null, "wf.yml", null, null, null, null);

                await Assert.That(config.GetDominantLineEnding()).IsEqualTo(FixFormatting.DetectDominantLineEnding(utf8)).Because(text);
                await Assert.That(config.GetIndentationUnit()).IsEqualTo(FixFormatting.InferIndentationUnit(utf8)).Because(text);
            }
        }
    }

    private static IEnumerable<(byte[] Utf8, int[] LineStarts, string Text)> Cases()
    {
        foreach (var document in Documents)
        {
            var utf8 = Encoding.UTF8.GetBytes(document);
            yield return (utf8, new LintConfig { Utf8Yaml = utf8 }.GetLineStarts(), document.ReplaceLineEndings("|"));
        }
    }

    private static List<(int Start, int End)> LineTable(byte[] utf8)
    {
        var lines = new List<(int Start, int End)>();
        var start = 0;
        for (var i = 0; i <= utf8.Length; i++)
        {
            if (i < utf8.Length && utf8[i] != (byte)'\n')
            {
                continue;
            }

            lines.Add((start, i > start && utf8[i - 1] == (byte)'\r' ? i - 1 : i));
            start = i + 1;
        }

        return lines;
    }

    private static string Indentation(byte[] utf8, (int Start, int End) line)
    {
        var end = line.Start;
        while (end < line.End && utf8[end] is (byte)' ' or (byte)'\t')
        {
            end++;
        }

        return Encoding.UTF8.GetString(utf8, line.Start, end - line.Start);
    }
}
