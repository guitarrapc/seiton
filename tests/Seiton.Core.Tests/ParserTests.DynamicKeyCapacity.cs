using System.Text;
using Seiton.Core.Parsing;

namespace Seiton.Core.Tests;

public sealed partial class ParserTests
{
    [Test]
    public async Task Parse_EnvDuplicateKeyBeyond64Keys_ReportsDuplicate()
    {
        // Regression: duplicate detection silently stopped recording keys once the
        // 64-entry stackalloc key store was full, so a duplicate of the 65th+ key
        // produced no diagnostic.
        var sb = new StringBuilder();
        sb.Append("on: push\nenv:\n");
        for (var i = 1; i <= 65; i++)
        {
            sb.Append("  VAR_").Append(i.ToString("D3")).Append(": v").Append(i).Append('\n');
        }

        // Duplicate of the 65th key (beyond the 64-entry stackalloc capacity)
        sb.Append("  VAR_065: dup\n");
        sb.Append("jobs: {}\n");

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(sb.ToString()), "env-overflow.yml", out _);

        await Assert.That(result.HasFatalError).IsFalse();
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("key \"VAR_065\" is duplicated in \"env\" section", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Parse_EnvDuplicateOfEarlyKeyWithManyKeys_StillReportsDuplicate()
    {
        // Positive control: a duplicate of an early key must stay detected even when
        // the mapping has more than 64 keys in total.
        var sb = new StringBuilder();
        sb.Append("on: push\nenv:\n");
        for (var i = 1; i <= 70; i++)
        {
            sb.Append("  VAR_").Append(i.ToString("D3")).Append(": v").Append(i).Append('\n');
        }

        sb.Append("  VAR_001: dup\n");
        sb.Append("jobs: {}\n");

        var result = WorkflowParser.ParseDirect(Encoding.UTF8.GetBytes(sb.ToString()), "env-overflow-early.yml", out _);

        await Assert.That(result.HasFatalError).IsFalse();
        await Assert.That(result.Diagnostics.Any(x => x.Message.Contains("key \"VAR_001\" is duplicated in \"env\" section", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    [Arguments(1)]
    [Arguments(63)]
    [Arguments(64)]
    [Arguments(65)]
    [Arguments(66)]
    [Arguments(128)]
    [Arguments(129)]
    [Arguments(130)]
    [Arguments(257)]
    [Arguments(1025)]
    public async Task Parse_EnvEachKeyTwice_ReportsEachSecondKeyAtTheFirst(int count)
    {
        var sb = new StringBuilder();
        sb.Append("on: push\nenv:\n");
        for (var i = 0; i < count; i++)
        {
            sb.Append("  VAR_").Append(i).Append(": first\n");
        }

        var unique = DuplicateMessages(sb + "jobs: {}\n");
        for (var i = count - 1; i >= 0; i--)
        {
            sb.Append("  var_").Append(i).Append(": second\n");
        }

        var messages = DuplicateMessages(sb + "jobs: {}\n");

        var expected = new List<string>();
        for (var i = count - 1; i >= 0; i--)
        {
            expected.Add($"key \"var_{i}\" is duplicated in \"env\" section. previously defined at line:{i + 3},col:3. note that this key is case insensitive");
        }

        await Assert.That(unique).IsEmpty();
        await Assert.That(messages).IsEquivalentTo(expected, TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    [Arguments(0)]
    [Arguments(64)]
    [Arguments(200)]
    public async Task Parse_EnvKeysThatDifferInMoreThanLetterCase_AreNotDuplicates(int otherKeys)
    {
        // The two keys of each pair differ only in bit 5, which is the case of an ASCII letter.
        var sb = new StringBuilder();
        sb.Append("on: push\nenv:\n");
        for (var i = 0; i < otherKeys; i++)
        {
            sb.Append("  VAR_").Append(i).Append(": v\n");
        }

        sb.Append("""
              "a@": 1
              "a`": 2
              "a[": 3
              "a{": 4
              "É": 5
              "é": 6
              "A]": 7
              "a}": 8
            jobs: {}

            """.ReplaceLineEndings("\n"));

        await Assert.That(DuplicateMessages(sb.ToString())).IsEmpty();
    }

    [Test]
    [Arguments(0)]
    [Arguments(64)]
    [Arguments(200)]
    public async Task Parse_EnvKeyWithEscape_IsComparedByItsValue(int otherKeys)
    {
        var sb = new StringBuilder();
        sb.Append("on: push\nenv:\n");
        for (var i = 0; i < otherKeys; i++)
        {
            sb.Append("  VAR_").Append(i).Append(": v\n");
        }

        sb.Append("  NAME: 1\n  \"n\\x61me\": 2\njobs: {}\n");

        await Assert.That(DuplicateMessages(sb.ToString())).IsEquivalentTo(
            [$"key \"name\" is duplicated in \"env\" section. previously defined at line:{otherKeys + 3},col:3. note that this key is case insensitive"]);
    }

    // The first key has escapes, so its source text is not its value. The plain key with that source text is another value.
    [Test]
    [Arguments(0)]
    [Arguments(64)]
    [Arguments(200)]
    public async Task Parse_EnvKeyAfterKeyWithEscape_IsComparedWithItsValue(int otherKeys)
    {
        var sb = new StringBuilder();
        sb.Append("on: push\nenv:\n");
        for (var i = 0; i < otherKeys; i++)
        {
            sb.Append("  VAR_").Append(i).Append(": v\n");
        }

        sb.Append("  \"n\\x61me\": 1\n  n\\x61me: 2\n  NAME: 3\njobs: {}\n");

        await Assert.That(DuplicateMessages(sb.ToString())).IsEquivalentTo(
            [$"key \"NAME\" is duplicated in \"env\" section. previously defined at line:{otherKeys + 3},col:4. note that this key is case insensitive"]);
    }

    [Test]
    [Arguments("\n")]
    [Arguments("\r\n")]
    public async Task Parse_DuplicateKeys_ReportThePositionOfTheFirstKey(string lineEnding)
    {
        // The first keys are asked for backwards, forwards and again, in mappings on many lines and on one line.
        var yaml = """
            # あ
            on: push
            jobs:
              a:
                runs-on: x
                env:
                  First: v
                  "Quoted": v

                  Third: v
                  third: w
                  first: w
                  quoted: w
                  FIRST: w
                steps: [{run: x}]
              b:
                runs-on: x
                env: {Left: v, あ: v, Right: v, right: w, left: w, あ: w}
                steps: [{run: x}]
              c:
                runs-on: x
                outputs:
                  あ: あ
                  Out: v
                  OUT: w
                steps: [{run: x}]
              A:
                runs-on: x
            """.ReplaceLineEndings(lineEnding);

        var utf8 = Encoding.UTF8.GetBytes(yaml);
        string At(string text)
        {
            var before = utf8.AsSpan(0, utf8.AsSpan().IndexOf(Encoding.UTF8.GetBytes(text)));
            return $"line:{before.Count((byte)'\n') + 1},col:{before.Length - before.LastIndexOf((byte)'\n')}";
        }

        string[] expected =
        [
            At("Third: v"), At("First: v"), At("Quoted\": v"), At("First: v"),
            At("Right: v"), At("Left: v"), At("あ: v"),
            At("Out: v"),
            At("a:" + lineEnding),
        ];
        var positions = DuplicateMessages(yaml).Select(message => message.Split("previously defined at ")[1].Split('.')[0]);

        await Assert.That(positions).IsEquivalentTo(expected, TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    // The plain key and the quoted key have the same text in the source and different values, so both are kept. The
    // duplicate comes after the 64th key, when the keys are in the hash table.
    [Test]
    public async Task Parse_DuplicateOfTheFirstOfTwoKeysWithTheSameText_AfterTheTableGrows_ShowsTheFirst()
    {
        var filler = string.Concat(Enumerable.Range(0, 70).Select(i => $"  F{i}: v\n"));
        var yaml = $"on: push\nenv:\n  a\\x62: v\n  \"a\\x62\": v\n{filler}  a\\x62: v\njobs: {{d: {{runs-on: x, steps: [{{run: x}}]}}}}\n";

        await Assert.That(DuplicateMessages(yaml)).IsEquivalentTo(["key \"a\\x62\" is duplicated in \"env\" section. previously defined at line:3,col:3. note that this key is case insensitive"]);
    }

    private static List<string> DuplicateMessages(string yaml)
    {
        using var result = WorkflowParser.Parse(Encoding.UTF8.GetBytes(yaml), "wf.yml");
        var messages = new List<string>();
        foreach (var diagnostic in result.Diagnostics)
        {
            if (diagnostic.Message.Contains("is duplicated in", StringComparison.Ordinal))
            {
                messages.Add(diagnostic.Message);
            }
        }

        return messages;
    }
}
